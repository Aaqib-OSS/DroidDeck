using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DroidDeck.Lib;
using Microsoft.Extensions.Logging;

namespace DroidDeck.Services
{
    /// <summary>Um tema de cores feito pelo usuario ou por terceiros: so dados.</summary>
    public class ThemeDefinition
    {
        public int Format { get; set; } = ThemeService.FormatVersion;
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public ThemeColors Colors { get; set; } = new();
        public string TileStyle { get; set; } = "solid";
    }

    /// <summary>Cores em #RRGGBB. Active e Foreground sao opcionais (ausentes = padrao do app).</summary>
    public class ThemeColors
    {
        public string Accent { get; set; } = "";
        public string Background { get; set; } = "";
        public string Surface { get; set; } = "";
        public string Tile { get; set; } = "";
        public string Outline { get; set; } = "";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Active { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Foreground { get; set; }
    }

    /// <summary>
    /// Temas instalados: um JSON por tema em %AppData%\DroidDeck\Themes. O arquivo importado
    /// passa por <see cref="Parse"/> e o que e gravado e a versao normalizada, so com os
    /// campos conhecidos. O app le o mesmo formato (core/theme/theme_file.dart).
    /// </summary>
    public class ThemeService
    {
        public const int FormatVersion = 1;
        public const int MaxSize = 16 * 1024;
        public const int MaxThemes = 100;
        public const int MaxNameLength = 40;
        public const int MaxIdLength = 64;

        /// <summary>Ids dos temas que vem no app (kThemePresets; um teste confere a lista).</summary>
        public static readonly IReadOnlySet<string> BuiltInIds =
            new HashSet<string>(StringComparer.Ordinal) { "classico", "neon", "oled", "ambar", "synthwave" };

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };

        private readonly ILogger<ThemeService> _logger;
        private readonly string _directory;
        private readonly object _lock = new();

        public ThemeService(ILogger<ThemeService> logger)
        {
            _logger = logger;
            _directory = Path.Combine(AppPaths.RoamingDir, "Themes");
        }

        /// <summary>
        /// O id vira nome de arquivo: so a-z, 0-9, "-" e "_" (sem separadores nem "."), em
        /// minusculas porque o Windows nao diferencia maiusculas. Nomes de dispositivo do
        /// Windows (con, nul, com1...) e os ids dos temas do app ficam de fora.
        /// </summary>
        public static bool IsValidId(string? id) => HasValidIdChars(id) && !IsReservedId(id!);

        private static bool HasValidIdChars(string? id) =>
            !string.IsNullOrEmpty(id) && id.Length <= MaxIdLength &&
            (char.IsAsciiLetterLower(id[0]) || char.IsAsciiDigit(id[0])) &&
            id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-' || c == '_');

        private static bool IsReservedId(string id) =>
            BuiltInIds.Contains(id) || id is "con" or "prn" or "aux" or "nul" ||
            (id.Length == 4 && char.IsAsciiDigit(id[3]) &&
             (id.StartsWith("com", StringComparison.Ordinal) || id.StartsWith("lpt", StringComparison.Ordinal)));

        /// <summary>
        /// Le e valida um arquivo de tema. Campos desconhecidos sao ignorados. Lanca
        /// <see cref="LocalizedException"/> dizendo o que esta errado.
        /// </summary>
        public static ThemeDefinition Parse(byte[] data)
        {
            if (data.Length > MaxSize)
                throw new LocalizedException("O arquivo de tema é grande demais (máximo de {max} KB).", ("max", MaxSize / 1024));
            try
            {
                // O Bloco de Notas pode gravar com BOM, que o leitor de JSON nao aceita.
                var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data).TrimStart('﻿');
                using var doc = JsonDocument.Parse(text);
                return Read(doc.RootElement);
            }
            catch (LocalizedException)
            {
                throw;
            }
            // InvalidOperationException: texto com escape de surrogate solto.
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
            {
                throw new LocalizedException("O arquivo de tema não é um JSON válido.");
            }
        }

        private static ThemeDefinition Read(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format))
                throw new LocalizedException("Não é um tema do DroidDeck (falta o campo \"format\").");
            if (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version < 1)
                throw new LocalizedException("O campo \"format\" do tema deve ser o número {version}.", ("version", FormatVersion));
            if (version > FormatVersion)
                throw new LocalizedException("Tema de uma versão mais nova do DroidDeck. Atualize o DroidDeck no PC.");

            var id = Text(root, "id");
            if (!HasValidIdChars(id))
                throw new LocalizedException(
                    "Id de tema inválido: use de 1 a 64 letras minúsculas sem acento, números, \"-\" ou \"_\", começando por letra ou número.");
            if (IsReservedId(id))
                throw new LocalizedException("O id \"{id}\" é reservado. Escolha outro.", ("id", id));

            var name = Text(root, "name").Trim();
            if (name.Length == 0 || name.Length > MaxNameLength || name.Any(char.IsControl))
                throw new LocalizedException("O nome do tema deve ter de 1 a {max} caracteres.", ("max", MaxNameLength));

            if (!root.TryGetProperty("colors", out var colors) || colors.ValueKind != JsonValueKind.Object)
                throw new LocalizedException("O campo \"{field}\" do tema é obrigatório.", ("field", "colors"));

            var style = Text(root, "tileStyle");
            if (style is not ("solid" or "outline" or "frame"))
                throw new LocalizedException("O campo \"tileStyle\" do tema deve ser \"solid\", \"outline\" ou \"frame\".");

            return new ThemeDefinition
            {
                Id = id,
                Name = name,
                TileStyle = style,
                Colors = new ThemeColors
                {
                    Accent = Color(colors, "accent"),
                    Background = Color(colors, "background"),
                    Surface = Color(colors, "surface"),
                    Tile = Color(colors, "tile"),
                    Outline = Color(colors, "outline"),
                    Active = OptionalColor(colors, "active"),
                    Foreground = OptionalColor(colors, "foreground"),
                },
            };
        }

        private static string Text(JsonElement obj, string field) =>
            obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()!
                : throw new LocalizedException("O campo \"{field}\" do tema é obrigatório.", ("field", field));

        private static string Color(JsonElement colors, string field) =>
            OptionalColor(colors, field)
                ?? throw new LocalizedException("O campo \"{field}\" do tema é obrigatório.", ("field", "colors." + field));

        /// <summary>Null se o campo nao veio; erro se veio fora do formato #RRGGBB.</summary>
        private static string? OptionalColor(JsonElement colors, string field)
        {
            if (!colors.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            if (text.Length != 7 || text[0] != '#' || !text.Skip(1).All(char.IsAsciiHexDigit))
                throw new LocalizedException("A cor \"{field}\" do tema deve estar no formato #RRGGBB.", ("field", "colors." + field));
            return text.ToUpperInvariant();
        }

        /// <summary>Temas instalados, em ordem de nome. Arquivo invalido fica de fora (vai para o log).</summary>
        public List<ThemeDefinition> List()
        {
            lock (_lock)
            {
                var themes = new List<ThemeDefinition>();
                if (!Directory.Exists(_directory)) return themes;
                foreach (var file in Directory.GetFiles(_directory, "*.json"))
                {
                    try
                    {
                        if (new FileInfo(file).Length > MaxSize) throw new InvalidDataException("Theme file too large");
                        var theme = Parse(File.ReadAllBytes(file));
                        // O arquivo tem o nome do id: sem isso, excluir nao acharia o tema.
                        if (Path.GetFileName(file) != theme.Id + ".json")
                            throw new InvalidDataException("Theme file name does not match its id");
                        themes.Add(theme);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Ignoring theme file {File}", file);
                    }
                }
                return themes.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(t => t.Id, StringComparer.Ordinal)
                    .ToList();
            }
        }

        /// <summary>Instala um tema ja validado; um com o mesmo id e substituido.</summary>
        public void Save(ThemeDefinition theme)
        {
            // O id compoe o caminho: confere de novo, mesmo vindo de Parse.
            if (!IsValidId(theme.Id)) throw new ArgumentException("Invalid theme id", nameof(theme));
            lock (_lock)
            {
                Directory.CreateDirectory(_directory);
                var path = PathOf(theme.Id);
                if (!File.Exists(path) && List().Count >= MaxThemes)
                    throw new LocalizedException("Limite de {max} temas instalados. Exclua um antes de importar outro.", ("max", MaxThemes));
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(theme, Json));
                File.Move(tmp, path, overwrite: true);
            }
        }

        /// <summary>False se o id e invalido ou o tema nao existe.</summary>
        public bool Delete(string id)
        {
            if (!IsValidId(id)) return false;
            lock (_lock)
            {
                var path = PathOf(id);
                if (!File.Exists(path)) return false;
                File.Delete(path);
                return true;
            }
        }

        private string PathOf(string id) => Path.Combine(_directory, id + ".json");
    }
}
