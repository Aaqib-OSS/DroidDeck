using System.IO.Compression;
using DroidDeck.Lib;
using DroidDeck.Services;

namespace DroidDeck.Plugins
{
    /// <summary>Limites de um pacote de plugin. Os testes usam valores pequenos.</summary>
    public sealed record PluginPackageLimits
    {
        public const long MaxArchiveSize = 100L * 1024 * 1024;

        public long ArchiveBytes { get; init; } = MaxArchiveSize;
        /// <summary>Arquivos e pastas no zip.</summary>
        public int Entries { get; init; } = 10_000;
        /// <summary>Um arquivo descompactado (um .exe com tudo embutido passa de dezenas de MB).</summary>
        public long FileBytes { get; init; } = 150L * 1024 * 1024;
        /// <summary>Tudo descompactado, contado na leitura.</summary>
        public long TotalBytes { get; init; } = 300L * 1024 * 1024;
    }

    /// <summary>
    /// Descompacta um .streamDeckPlugin: um zip com uma unica pasta *.sdPlugin. O arquivo e
    /// tratado como hostil: nada sai da pasta de destino, links sao recusados, nomes que o
    /// Windows mudaria sao recusados e os tamanhos sao contados na leitura. Pacotes
    /// protegidos nao sao abertos: nao ha tentativa de decifrar nada.
    /// </summary>
    public static class PluginPackage
    {
        private const string Suffix = ".sdPlugin";
        private const int MaxRelativePath = 200;

        private static LocalizedException NotAPlugin() => new(
            "Não é um pacote de plugin válido (.streamDeckPlugin com uma única pasta .sdPlugin).");

        private static LocalizedException BadPaths() => new(
            "O pacote do plugin tem caminhos ou links inválidos e foi recusado.");

        public static LocalizedException TooLarge(long maxBytes) => new(
            "O pacote do plugin é grande demais (máximo de {max} MB).", ("max", maxBytes / (1024 * 1024)));

        /// <summary>
        /// Extrai para <paramref name="destination"/> (que nao deve existir) e devolve o caminho
        /// da pasta *.sdPlugin criada dentro dela. Em caso de erro, quem chamou apaga o destino.
        /// </summary>
        public static string Extract(Stream stream, string destination, PluginPackageLimits limits)
        {
            if (stream.Length > limits.ArchiveBytes) throw TooLarge(limits.ArchiveBytes);
            try
            {
                ZipGuard.CheckDirectory(stream, limits.Entries, NotAPlugin,
                    () => new LocalizedException("O pacote do plugin tem arquivos demais (máximo de {max}).", ("max", limits.Entries)),
                    PluginManifest.Protected);
                stream.Position = 0;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                return ExtractEntries(zip, Path.GetFullPath(destination), limits);
            }
            catch (InvalidDataException)
            {
                throw NotAPlugin();
            }
        }

        private static string ExtractEntries(ZipArchive zip, string destination, PluginPackageLimits limits)
        {
            // Tudo e conferido antes de a primeira linha ir para o disco.
            string? root = null;
            var files = new List<(ZipArchiveEntry entry, string path)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                // Sobras de quem compactou no Mac.
                if (name.StartsWith("__MACOSX/", StringComparison.Ordinal)) continue;
                if (IsLink(entry)) throw BadPaths();

                var directory = name.EndsWith('/');
                var parts = (directory ? name[..^1] : name).Split('/');
                if (name.Length > MaxRelativePath || !parts.All(IsSafeSegment)) throw BadPaths();

                if (!parts[0].EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) || (!directory && parts.Length == 1))
                    throw NotAPlugin();
                root ??= parts[0];
                if (!string.Equals(root, parts[0], StringComparison.Ordinal)) throw NotAPlugin();
                if (directory) continue;

                if (!seen.Add(name)) throw BadPaths();
                files.Add((entry, name));
            }
            if (root == null || !seen.Contains(root + "/manifest.json")) throw NotAPlugin();

            long total = 0;
            var buffer = new byte[64 * 1024];
            Directory.CreateDirectory(destination);
            foreach (var (entry, name) in files)
            {
                var target = Path.GetFullPath(Path.Combine(destination, name));
                if (!target.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw BadPaths();
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var input = entry.Open();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    long size = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        // O tamanho declarado no zip nao vale nada: conta o que sai.
                        size += read;
                        total += read;
                        if (size > limits.FileBytes) throw TooLarge(limits.FileBytes);
                        if (total > limits.TotalBytes) throw TooLarge(limits.TotalBytes);
                        output.Write(buffer, 0, read);
                    }
                }
                catch (IOException)
                {
                    // Arquivo e pasta com o mesmo nome, nome que o Windows nao aceita...
                    throw BadPaths();
                }
            }
            return Path.Combine(destination, root);
        }

        /// <summary>Link simbolico (atributos do Unix) ou ponto de nova analise (do Windows).</summary>
        private static bool IsLink(ZipArchiveEntry entry) =>
            ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & 0x400) != 0;

        internal static bool IsSafeSegment(string part)
        {
            if (part.Length == 0 || part.Length > 120 || part is "." or "..") return false;
            // O Windows corta ponto e espaco do fim: dois nomes virariam o mesmo arquivo.
            if (part[^1] is '.' or ' ') return false;
            if (part.Any(c => char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|')) return false;
            var stem = part.Split('.')[0].TrimEnd(' ').ToLowerInvariant();
            return !(stem is "con" or "prn" or "aux" or "nul" ||
                     (stem.Length == 4 && (stem.StartsWith("com") || stem.StartsWith("lpt")) && char.IsDigit(stem[3])));
        }
    }
}
