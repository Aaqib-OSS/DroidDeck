using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DroidDeck.Lib;
using Microsoft.Extensions.Logging;

namespace DroidDeck.Services
{
    /// <summary>Limites de um pacote de icones. Os testes usam valores pequenos.</summary>
    public sealed record IconPackLimits
    {
        public long ArchiveBytes { get; init; } = IconPackService.MaxArchiveSize;
        /// <summary>Arquivos e pastas no zip, usados ou nao.</summary>
        public int Entries { get; init; } = 25_000;
        /// <summary>Icones listados no icons.json.</summary>
        public int Icons { get; init; } = 20_000;
        /// <summary>Um icone descompactado. E tambem o maximo que um botao guarda de um animado.</summary>
        public int IconBytes { get; init; } = 1024 * 1024;
        public int SvgBytes { get; init; } = 512 * 1024;
        /// <summary>Tudo que e descompactado numa importacao, contado na leitura.</summary>
        public long TotalBytes { get; init; } = 200L * 1024 * 1024;
        public int ManifestBytes { get; init; } = 64 * 1024;
        public int IconListBytes { get; init; } = 8 * 1024 * 1024;
        /// <summary>Texto de licenca guardado; o que passar e cortado.</summary>
        public int LicenseBytes { get; init; } = 256 * 1024;
        public int Packs { get; init; } = 30;
    }

    /// <summary>Quantos icones do icons.json ficaram de fora, por motivo.</summary>
    public class IconPackSkipped
    {
        /// <summary>Tipo de arquivo que o DroidDeck nao usa.</summary>
        public int Unsupported { get; set; }
        /// <summary>Arquivo ou imagem (em pixels) grande demais.</summary>
        public int TooLarge { get; set; }
        /// <summary>SVG com script, referencia externa ou encadeada, ou que nao e SVG.</summary>
        public int Unsafe { get; set; }
        /// <summary>Caminho invalido ou repetido, arquivo ausente, corrompido ou com outro conteudo.</summary>
        public int Invalid { get; set; }

        public int Total() => Unsupported + TooLarge + Unsafe + Invalid;
    }

    public class IconPackSummary
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Author { get; set; } = "";
        public string Version { get; set; } = "";
        public string Description { get; set; } = "";
        public string Url { get; set; } = "";
        public bool HasLicense { get; set; }
        public int Count { get; set; }
        public IconPackSkipped Skipped { get; set; } = new();
    }

    /// <summary>Um icone numa listagem. Index e o endereco da imagem dentro do pacote.</summary>
    public record IconPackItem(int Index, string Name, string[] Tags, string Type);

    public record IconPackPage(int Total, int Offset, List<IconPackItem> Items);

    /// <summary>
    /// Pacotes de icones no formato dos do Stream Deck (zip com manifest.json, icons.json e
    /// icons/, com ou sem uma pasta *.sdIconPack em volta), guardados em
    /// %AppData%\DroidDeck\IconPacks. O arquivo e tratado como hostil: nenhum nome que vem
    /// dele vai para o disco (cada icone vira "numero.tipo"), os tamanhos sao contados na
    /// leitura e cada imagem e conferida pelo conteudo. Pacotes protegidos nao sao abertos.
    ///
    /// O botao guarda uma copia da imagem escolhida, entao o pacote pode ser excluido (e nao
    /// entra no backup) sem mudar o deck.
    /// </summary>
    public class IconPackService
    {
        public const long MaxArchiveSize = 100L * 1024 * 1024;
        public const int MaxPageSize = 200;

        private static readonly Regex ValidId = new(@"\A[a-z0-9][a-z0-9-]{0,40}-[0-9a-f]{8}\z");
        private static readonly Regex StoredFile = new(@"\A[0-9]{1,6}\.(png|jpg|gif|webp|svg)\z");
        private static readonly HashSet<string> ImageExtensions =
            new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg" };

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly JsonDocumentOptions Lenient =
            new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

        private sealed class StoredIcon
        {
            public string File { get; set; } = "";
            public string Name { get; set; } = "";
            public string[] Tags { get; set; } = Array.Empty<string>();
        }

        private sealed class StoredPack
        {
            public IconPackSummary Info { get; set; } = new();
            public List<StoredIcon> Icons { get; set; } = new();
        }

        private readonly ILogger<IconPackService> _logger;
        private readonly string _directory;
        private readonly IconPackLimits _limits;
        private readonly object _lock = new();
        private readonly object _importLock = new();
        private readonly Dictionary<string, StoredPack> _cache = new(StringComparer.Ordinal);

        public IconPackService(ILogger<IconPackService> logger) : this(logger, new IconPackLimits()) { }

        internal IconPackService(ILogger<IconPackService> logger, IconPackLimits limits, string? directory = null)
        {
            _logger = logger;
            _limits = limits;
            _directory = directory ?? Path.Combine(AppPaths.RoamingDir, "IconPacks");
        }

        public static bool IsValidId(string? id) => id != null && ValidId.IsMatch(id);

        // ---- Importacao ----

        /// <summary>
        /// Arquivo temporario para receber o envio, ja na pasta dos pacotes. Some ao fechar.
        /// </summary>
        public FileStream CreateUploadFile()
        {
            Directory.CreateDirectory(_directory);
            return new FileStream(Path.Combine(_directory, $".upload-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        }

        public LocalizedException ArchiveTooLarge() =>
            new("O pacote de ícones é grande demais (máximo de {max} MB).", ("max", _limits.ArchiveBytes / (1024 * 1024)));

        /// <summary>
        /// Instala um pacote (o mesmo nome e autor substituem o instalado). Lanca
        /// <see cref="LocalizedException"/> dizendo por que o arquivo foi recusado.
        /// </summary>
        public IconPackSummary Import(Stream stream)
        {
            if (stream.Length > _limits.ArchiveBytes) throw ArchiveTooLarge();
            lock (_importLock)
            {
                Directory.CreateDirectory(_directory);
                RemoveLeftovers();
                var staging = Path.Combine(_directory, $".staging-{Guid.NewGuid():N}");
                try
                {
                    CheckDirectoryOfZip(stream);
                    stream.Position = 0;
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                    var pack = Extract(zip, staging);
                    Install(staging, pack);
                    return pack.Info;
                }
                catch (InvalidDataException)
                {
                    throw NotAPack();
                }
                // JSON com escape de surrogate solto num nome de campo. (LocalizedException
                // tambem e uma InvalidOperationException: essa ja diz o que houve.)
                catch (InvalidOperationException ex) when (ex is not LocalizedException)
                {
                    throw NotAPack();
                }
                finally
                {
                    TryDelete(staging);
                }
            }
        }

        private static LocalizedException NotAPack() => new(
            "Não é um pacote de ícones válido. Pacotes protegidos ou criptografados não são suportados.");

        private static LocalizedException Protected() => new(
            "Este pacote de ícones é protegido (criptografado). O DroidDeck não abre pacotes protegidos.");

        /// <summary>
        /// Le o indice do zip antes do ZipArchive, que carregaria na memoria quantas entradas
        /// viessem, e reconhece entradas criptografadas (que ele nao informa).
        /// </summary>
        private void CheckDirectoryOfZip(Stream stream)
        {
            var head = new byte[4];
            stream.Position = 0;
            if (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4 ||
                !head.AsSpan().SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }))
                throw NotAPack();

            // O registro final fica no fim, antes de um comentario de ate 64 KB.
            var tail = new byte[(int)Math.Min(stream.Length, 65_557)];
            var tailStart = stream.Length - tail.Length;
            stream.Position = tailStart;
            stream.ReadExactly(tail);
            var end = -1;
            for (var i = tail.Length - 22; i >= 0 && end < 0; i--)
                if (BitConverter.ToUInt32(tail, i) == 0x06054B50) end = i;
            if (end < 0) throw NotAPack();

            long offset = BitConverter.ToUInt32(tail, end + 16);
            if (offset == uint.MaxValue || BitConverter.ToUInt16(tail, end + 10) == ushort.MaxValue)
            {
                // Zip64: o localizador vem logo antes e aponta para o registro com o indice.
                var locator = new byte[20];
                var locatorAt = tailStart + end - 20;
                if (locatorAt < 0) throw NotAPack();
                stream.Position = locatorAt;
                stream.ReadExactly(locator);
                if (BitConverter.ToUInt32(locator, 0) != 0x07064B50) throw NotAPack();
                var recordAt = BitConverter.ToInt64(locator, 8);
                var record = new byte[56];
                if (recordAt < 0 || recordAt > stream.Length - record.Length) throw NotAPack();
                stream.Position = recordAt;
                stream.ReadExactly(record);
                if (BitConverter.ToUInt32(record, 0) != 0x06064B50) throw NotAPack();
                offset = BitConverter.ToInt64(record, 48);
            }
            if (offset < 0 || offset >= stream.Length) throw NotAPack();

            // Como o ZipArchive: le registro por registro enquanto a assinatura bater.
            var header = new byte[46];
            var count = 0;
            stream.Position = offset;
            while (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length &&
                   BitConverter.ToUInt32(header, 0) == 0x02014B50)
            {
                if (++count > _limits.Entries)
                    throw new LocalizedException("O pacote tem arquivos demais (máximo de {max}).", ("max", _limits.Entries));
                var flags = BitConverter.ToUInt16(header, 8);
                var method = BitConverter.ToUInt16(header, 10);
                // Bit 0: criptografada. Metodo 99: AES.
                if ((flags & 1) != 0 || method == 99) throw Protected();
                stream.Position += BitConverter.ToUInt16(header, 28) + BitConverter.ToUInt16(header, 30) +
                                   BitConverter.ToUInt16(header, 32);
            }
        }

        /// <summary>Conta o que sai do zip: o tamanho declarado no cabecalho nao vale nada.</summary>
        private sealed class Budget
        {
            private readonly long _max;
            private long _used;

            public Budget(long max) => _max = max;

            /// <summary>
            /// Ate <paramref name="cap"/> bytes da entrada. Truncated quando ela tem mais.
            /// </summary>
            public (byte[] data, bool truncated) Read(ZipArchiveEntry entry, int cap)
            {
                using var input = entry.Open();
                using var output = new MemoryStream();
                var buffer = new byte[16 * 1024];
                while (output.Length <= cap)
                {
                    var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, cap + 1 - output.Length));
                    if (read == 0) return (output.ToArray(), false);
                    _used += read;
                    if (_used > _max)
                        throw new LocalizedException(
                            "O pacote descompactado é grande demais (máximo de {max} MB).", ("max", _max / (1024 * 1024)));
                    output.Write(buffer, 0, read);
                }
                return (output.ToArray().AsSpan(0, cap).ToArray(), true);
            }
        }

        private StoredPack Extract(ZipArchive zip, string staging)
        {
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                // Nada daqui vira caminho no disco, mas um arquivo assim nao e um pacote.
                if (name.StartsWith('/') || (name.Length > 1 && name[1] == ':') || name.Split('/').Contains(".."))
                    throw new LocalizedException("O pacote tem caminhos inválidos no zip e foi recusado.");
                entries.TryAdd(name, entry);
            }

            // manifest.json na raiz ou dentro de uma pasta <algo>.sdIconPack.
            var roots = entries.Keys
                .Where(k => k.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase))
                .Select(k => k[..^"manifest.json".Length])
                .Where(dir => dir.Length == 0 ||
                              (dir.IndexOf('/') == dir.Length - 1 &&
                               dir.EndsWith(".sdIconPack/", StringComparison.OrdinalIgnoreCase)))
                .Where(dir => entries.ContainsKey(dir + "icons.json"))
                .ToList();
            if (roots.Count == 0)
                throw new LocalizedException(
                    "Não é um pacote de ícones: faltam o manifest.json e o icons.json (na raiz ou numa pasta .sdIconPack).");
            if (roots.Count > 1)
                throw new LocalizedException("O arquivo tem mais de um pacote de ícones. Importe um de cada vez.");
            var root = roots[0];

            var budget = new Budget(_limits.TotalBytes);
            using var manifest = ReadJson(budget, entries[root + "manifest.json"], _limits.ManifestBytes, "manifest.json");
            if (manifest.RootElement.ValueKind != JsonValueKind.Object) throw BadJson("manifest.json");
            var info = new IconPackSummary
            {
                Name = Text(manifest.RootElement, "Name", 100),
                Author = Text(manifest.RootElement, "Author", 200),
                Version = Text(manifest.RootElement, "Version", 40),
                Description = Text(manifest.RootElement, "Description", 1000),
                Url = Text(manifest.RootElement, "URL", 300),
            };
            if (info.Name.Length == 0)
                throw new LocalizedException("O manifest.json do pacote não tem o campo \"Name\".");
            info.Id = IdFor(info.Name, info.Author);
            lock (_lock)
            {
                if (!Directory.Exists(PathOf(info.Id)) && List().Count >= _limits.Packs)
                    throw new LocalizedException(
                        "Limite de {max} pacotes de ícones. Exclua um antes de importar outro.", ("max", _limits.Packs));
            }

            using var list = ReadJson(budget, entries[root + "icons.json"], _limits.IconListBytes, "icons.json");
            if (list.RootElement.ValueKind != JsonValueKind.Array) throw BadJson("icons.json");
            if (list.RootElement.GetArrayLength() > _limits.Icons)
                throw new LocalizedException("O pacote tem ícones demais (máximo de {max}).", ("max", _limits.Icons));

            var iconsDir = Path.Combine(staging, "icons");
            Directory.CreateDirectory(iconsDir);
            var pack = new StoredPack { Info = info };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list.RootElement.EnumerateArray())
            {
                var relative = item.ValueKind == JsonValueKind.Object ? Text(item, "path", 260, trim: false) : "";
                relative = relative.Replace('\\', '/');
                if (!IsInsideIcons(relative) || !seen.Add(relative))
                {
                    info.Skipped.Invalid++;
                    continue;
                }
                var extension = Path.GetExtension(relative);
                if (!ImageExtensions.Contains(extension))
                {
                    info.Skipped.Unsupported++;
                    continue;
                }
                if (!entries.TryGetValue(root + "icons/" + relative, out var entry))
                {
                    info.Skipped.Invalid++;
                    continue;
                }
                if (ReadIcon(budget, entry, extension, info.Skipped) is not var (type, data)) continue;

                var file = $"{pack.Icons.Count}.{type}";
                File.WriteAllBytes(Path.Combine(iconsDir, file), data);
                var label = Text(item, "name", 100);
                pack.Icons.Add(new StoredIcon
                {
                    File = file,
                    Name = label.Length > 0 ? label : Path.GetFileNameWithoutExtension(relative),
                    Tags = Tags(item),
                });
            }

            if (pack.Icons.Count == 0)
                throw new LocalizedException(
                    "Nenhum ícone do pacote pôde ser usado ({skipped} ignorados).", ("skipped", info.Skipped.Total()));
            info.Count = pack.Icons.Count;

            if (ReadLicense(budget, entries, root, manifest.RootElement) is { } license)
            {
                File.WriteAllText(Path.Combine(staging, "license.txt"), license);
                info.HasLicense = true;
            }
            File.WriteAllText(Path.Combine(staging, "pack.json"), JsonSerializer.Serialize(pack, Json));
            return pack;
        }

        /// <summary>Tipo (pelo conteudo) e bytes a gravar, ou null contando o motivo.</summary>
        private (string type, byte[] data)? ReadIcon(
            Budget budget, ZipArchiveEntry entry, string extension, IconPackSkipped skipped)
        {
            var svg = extension.Equals(".svg", StringComparison.OrdinalIgnoreCase);
            try
            {
                var (data, truncated) = budget.Read(entry, svg ? _limits.SvgBytes : _limits.IconBytes);
                if (truncated)
                {
                    skipped.TooLarge++;
                    return null;
                }
                if (svg)
                {
                    if (IconPackImages.SanitizeSvg(data) is { } clean) return ("svg", clean);
                    skipped.Unsafe++;
                    return null;
                }
                if (IconPackImages.ReadRaster(data) is not var (type, width, height))
                {
                    skipped.Invalid++;
                    return null;
                }
                if (width > IconPackImages.MaxDimension || height > IconPackImages.MaxDimension)
                {
                    skipped.TooLarge++;
                    return null;
                }
                return (type, data);
            }
            catch (InvalidDataException)
            {
                skipped.Invalid++;
                return null;
            }
        }

        /// <summary>Caminho relativo a icons/ que nao sai dela.</summary>
        private static bool IsInsideIcons(string path) =>
            path.Length > 0 && !path.Contains(':') && !path.Any(char.IsControl) &&
            path.Split('/').All(part => part is not ("" or "." or ".."));

        private static LocalizedException BadJson(string file) =>
            new("O {file} do pacote não é um JSON válido.", ("file", file));

        private static JsonDocument ReadJson(Budget budget, ZipArchiveEntry entry, int cap, string name)
        {
            var (data, truncated) = budget.Read(entry, cap);
            if (truncated) throw new LocalizedException("O {file} do pacote é grande demais.", ("file", name));
            try
            {
                var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data).TrimStart('﻿');
                return JsonDocument.Parse(text, Lenient);
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
            {
                throw BadJson(name);
            }
        }

        /// <summary>Campo de texto opcional, sem caracteres de controle e cortado no limite.</summary>
        private static string Text(JsonElement obj, string field, int max, bool trim = true)
        {
            foreach (var property in obj.EnumerateObject())
            {
                if (!property.Name.Equals(field, StringComparison.OrdinalIgnoreCase)) continue;
                if (property.Value.ValueKind != JsonValueKind.String) return "";
                string text;
                try
                {
                    text = property.Value.GetString()!;
                }
                catch (InvalidOperationException)
                {
                    return ""; // escape de surrogate solto
                }
                // Um caminho cortado ou limpo apontaria para outro arquivo.
                if (!trim) return text.Length > max ? "" : text;
                text = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
                return text.Length > max ? text[..max] : text;
            }
            return "";
        }

        private static string[] Tags(JsonElement item)
        {
            foreach (var property in item.EnumerateObject())
            {
                if (!property.Name.Equals("tags", StringComparison.OrdinalIgnoreCase) ||
                    property.Value.ValueKind != JsonValueKind.Array) continue;
                var tags = new List<string>();
                foreach (var tag in property.Value.EnumerateArray().Take(20))
                {
                    if (tag.ValueKind != JsonValueKind.String) continue;
                    try
                    {
                        var text = tag.GetString()!.Trim();
                        if (text.Length is > 0 and <= 50) tags.Add(text);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
                return tags.ToArray();
            }
            return Array.Empty<string>();
        }

        /// <summary>
        /// O .txt que o manifesto aponta em "License" (a tabela da Elgato escreve "Licence"),
        /// ou o license.txt do pacote.
        /// </summary>
        private string? ReadLicense(
            Budget budget, Dictionary<string, ZipArchiveEntry> entries, string root, JsonElement manifest)
        {
            var declared = new[] { Text(manifest, "License", 260), Text(manifest, "Licence", 260) };
            foreach (var path in declared.Append("license.txt"))
            {
                var relative = path.Replace('\\', '/');
                if (!IsInsideIcons(relative) || !relative.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                    !entries.TryGetValue(root + relative, out var entry))
                    continue;
                try
                {
                    var (data, _) = budget.Read(entry, _limits.LicenseBytes);
                    var text = Encoding.UTF8.GetString(data).TrimStart('﻿').Trim();
                    if (text.Length > 0) return text;
                }
                catch (InvalidDataException)
                {
                }
            }
            return null;
        }

        /// <summary>
        /// Letras do nome mais um resumo de nome e autor: o mesmo pacote numa versao nova tem
        /// o mesmo id. O resumo no fim tambem evita nomes reservados do Windows (con, nul...).
        /// </summary>
        private static string IdFor(string name, string author)
        {
            var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (slug.Length > 40) slug = slug[..40].Trim('-');
            if (slug.Length == 0) slug = "pack";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name + "\n" + author));
            return slug + "-" + Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
        }

        private void Install(string staging, StoredPack pack)
        {
            lock (_lock)
            {
                var target = PathOf(pack.Info.Id);
                var old = Path.Combine(_directory, $".old-{Guid.NewGuid():N}");
                if (Directory.Exists(target)) Move(target, old);
                try
                {
                    Move(staging, target);
                }
                catch
                {
                    if (Directory.Exists(old)) Move(old, target);
                    throw;
                }
                finally
                {
                    _cache.Remove(pack.Info.Id);
                }
                TryDelete(old);
            }
        }

        /// <summary>O antivirus pode segurar por instantes uma pasta com arquivos recem-criados.</summary>
        private static void Move(string from, string to)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
                {
                    System.Threading.Thread.Sleep(100 * attempt);
                }
            }
        }

        private void RemoveLeftovers()
        {
            foreach (var dir in Directory.GetDirectories(_directory))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(".staging-") || name.StartsWith(".old-")) TryDelete(dir);
            }
        }

        private void TryDelete(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fica para a proxima importacao.
                _logger.LogWarning(ex, "Could not delete {Directory}", directory);
            }
        }

        // ---- Consulta ----

        private string PathOf(string id) => Path.Combine(_directory, id);

        /// <summary>Null se o id e invalido, o pacote nao existe ou esta estragado.</summary>
        private StoredPack? Load(string id)
        {
            if (!IsValidId(id)) return null;
            if (_cache.TryGetValue(id, out var cached)) return cached;
            var file = Path.Combine(PathOf(id), "pack.json");
            if (!File.Exists(file)) return null;
            try
            {
                var pack = JsonSerializer.Deserialize<StoredPack>(File.ReadAllText(file), Json);
                // Os nomes de arquivo compoem caminhos: conferidos mesmo vindo do nosso JSON.
                if (pack == null || pack.Info.Id != id || pack.Icons.Any(i => !StoredFile.IsMatch(i.File)))
                    throw new InvalidDataException("Invalid icon pack index");
                return _cache[id] = pack;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ignoring icon pack {Id}", id);
                return null;
            }
        }

        /// <summary>Pacotes instalados, em ordem de nome.</summary>
        public List<IconPackSummary> List()
        {
            lock (_lock)
            {
                if (!Directory.Exists(_directory)) return new();
                return Directory.GetDirectories(_directory)
                    .Select(dir => Load(Path.GetFileName(dir))?.Info)
                    .OfType<IconPackSummary>()
                    .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(p => p.Id, StringComparer.Ordinal)
                    .ToList();
            }
        }

        /// <summary>
        /// Uma pagina dos icones; <paramref name="query"/> filtra por nome e etiquetas (todas
        /// as palavras). Null se o pacote nao existe.
        /// </summary>
        public IconPackPage? Search(string id, string? query, int offset, int limit)
        {
            StoredPack? pack;
            lock (_lock) pack = Load(id);
            if (pack == null) return null;

            offset = Math.Max(0, offset);
            limit = Math.Clamp(limit, 1, MaxPageSize);
            var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var matches = pack.Icons
                .Select((icon, index) => (icon, index))
                .Where(x => words.All(w =>
                    x.icon.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    x.icon.Tags.Any(t => t.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .ToList();
            var items = matches.Skip(offset).Take(limit)
                .Select(x => new IconPackItem(x.index, x.icon.Name, x.icon.Tags, TypeOf(x.icon.File)))
                .ToList();
            return new IconPackPage(matches.Count, offset, items);
        }

        private static string TypeOf(string file) => Path.GetExtension(file)[1..];

        /// <summary>Bytes e Content-Type de um icone; null se nao existe.</summary>
        public (byte[] data, string contentType)? Image(string id, int index)
        {
            lock (_lock)
            {
                var pack = Load(id);
                if (pack == null || index < 0 || index >= pack.Icons.Count) return null;
                var file = pack.Icons[index].File;
                var path = Path.Combine(PathOf(id), "icons", file);
                if (!File.Exists(path)) return null;
                return (File.ReadAllBytes(path), IconPackImages.ContentTypes[TypeOf(file)]);
            }
        }

        /// <summary>Texto da licenca que veio no pacote; null se nao ha.</summary>
        public string? License(string id)
        {
            lock (_lock)
            {
                if (Load(id) == null) return null;
                var path = Path.Combine(PathOf(id), "license.txt");
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
        }

        /// <summary>False se o id e invalido ou o pacote nao existe.</summary>
        public bool Delete(string id)
        {
            if (!IsValidId(id)) return false;
            lock (_lock)
            {
                var path = PathOf(id);
                if (!Directory.Exists(path)) return false;
                // Sai da lista de uma vez; se um arquivo estiver preso, a sobra e apagada depois.
                var old = Path.Combine(_directory, $".old-{Guid.NewGuid():N}");
                Move(path, old);
                _cache.Remove(id);
                TryDelete(old);
                return true;
            }
        }
    }
}
