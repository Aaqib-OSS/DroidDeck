using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// As propriedades de um item de layout que podem vir da definicao ou do setFeedback, ja
    /// conferidas. Campo nulo = nao informado (vale o de baixo, ou o padrao de quem desenha).
    /// Value e o texto de um item "text" ou a imagem crua de um "pixmap"; Number, o valor de
    /// uma barra.
    /// </summary>
    public sealed record PluginItemProps
    {
        public string? Background { get; init; }
        public bool? Enabled { get; init; }
        public double? Opacity { get; init; }
        public int? ZOrder { get; init; }
        public string? Value { get; init; }
        public double? Number { get; init; }
        public double? Min { get; init; }
        public double? Max { get; init; }
        public int? Subtype { get; init; }
        public int? BorderWidth { get; init; }
        public int? BarHeight { get; init; }
        public string? BarBackground { get; init; }
        public string? BarFill { get; init; }
        public string? BarBorder { get; init; }
        public string? Color { get; init; }
        public string? Alignment { get; init; }
        public int? FontSize { get; init; }
        public int? FontWeight { get; init; }
        public string? Overflow { get; init; }

        public PluginItemProps Merge(PluginItemProps? over) => over == null ? this : new PluginItemProps
        {
            Background = over.Background ?? Background,
            Enabled = over.Enabled ?? Enabled,
            Opacity = over.Opacity ?? Opacity,
            ZOrder = over.ZOrder ?? ZOrder,
            Value = over.Value ?? Value,
            Number = over.Number ?? Number,
            Min = over.Min ?? Min,
            Max = over.Max ?? Max,
            Subtype = over.Subtype ?? Subtype,
            BorderWidth = over.BorderWidth ?? BorderWidth,
            BarHeight = over.BarHeight ?? BarHeight,
            BarBackground = over.BarBackground ?? BarBackground,
            BarFill = over.BarFill ?? BarFill,
            BarBorder = over.BarBorder ?? BarBorder,
            Color = over.Color ?? Color,
            Alignment = over.Alignment ?? Alignment,
            FontSize = over.FontSize ?? FontSize,
            FontWeight = over.FontWeight ?? FontWeight,
            Overflow = over.Overflow ?? Overflow,
        };
    }

    /// <summary>Um item de um layout. Chave, tipo e retangulo nao mudam depois.</summary>
    public sealed record PluginLayoutItem(
        string Key, string Type, int X, int Y, int Width, int Height, PluginItemProps Props);

    /// <summary>
    /// O layout da tela de um dial (a fatia de 200 x 100 da tela de toque do Stream Deck +):
    /// um dos embutidos ($X1, $A0, $A1, $B1, $B2, $C1) ou um JSON da pasta do plugin. Tudo o
    /// que vem do plugin e conferido aqui: quantidade de itens, limites, sobreposicao, cores,
    /// textos e caminhos. Ver o guia "Dials &amp; Touch Strip" do SDK oficial.
    /// </summary>
    public sealed class PluginLayout
    {
        public const int CanvasWidth = 200;
        public const int CanvasHeight = 100;
        public const string Default = "$X1";
        public const int MaxItems = 24;
        public const int MaxFileBytes = 32 * 1024;
        public const int MaxTextChars = 256;
        private const int MaxKeyChars = 64;
        private const int MaxColorChars = 400;
        private const int MaxGradientStops = 8;
        private const double MaxMagnitude = 1_000_000_000;

        private static readonly Regex SafeKey = new(@"\A[A-Za-z0-9_-]+\z");
        private static readonly Regex Hex = new(@"\A#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})\z");
        private static readonly Regex ColorName = new(@"\A[A-Za-z]{3,24}\z");

        private const string TitleItem =
            """{"key":"title","type":"text","rect":[16,10,136,24],"font":{"size":16,"weight":600},"alignment":"left"}""";

        private const string IconValueItems =
            """
            {"key":"icon","type":"pixmap","rect":[16,40,48,48]},
            {"key":"value","type":"text","rect":[76,40,108,32],"font":{"size":24,"weight":600},"alignment":"right"}
            """;

        // As definicoes publicadas no guia oficial, passadas pela mesma conferencia dos do plugin.
        private static readonly IReadOnlyDictionary<string, PluginLayout> BuiltIn = new Dictionary<string, string>
        {
            ["$X1"] = TitleItem + """,{"key":"icon","type":"pixmap","rect":[76,40,48,48]}""",
            ["$A0"] = """{"key":"full-canvas","type":"pixmap","rect":[0,0,200,100]},"""
                      + """{"key":"title","type":"text","rect":[16,10,136,24],"zOrder":1,"font":{"size":16,"weight":600},"alignment":"left"},"""
                      + """{"key":"canvas","type":"pixmap","rect":[16,34,136,54],"zOrder":1}""",
            ["$A1"] = TitleItem + "," + IconValueItems,
            ["$B1"] = TitleItem + "," + IconValueItems
                      + """,{"key":"indicator","type":"bar","rect":[76,74,108,12],"value":0,"subtype":4,"border_w":0}""",
            ["$B2"] = TitleItem + "," + IconValueItems
                      + """,{"key":"indicator","type":"gbar","rect":[76,74,108,20],"value":0,"subtype":4,"bar_h":12,"border_w":0,"bar_bg_c":"0:#ff0000,0.33:#a6d4ec,0.66:#f4b675,1:#00ff00"}""",
            ["$C1"] = TitleItem
                      + """,{"key":"icon1","type":"pixmap","rect":[16,40,24,24]},{"key":"icon2","type":"pixmap","rect":[16,68,24,24]},"""
                      + """{"key":"indicator1","type":"bar","rect":[48,46,136,12],"value":0,"subtype":4,"border_w":0},"""
                      + """{"key":"indicator2","type":"bar","rect":[48,74,136,12],"value":0,"subtype":4,"border_w":0}""",
        }.ToDictionary(p => p.Key, p => ParseBuiltIn(p.Key, p.Value), StringComparer.Ordinal);

        private static PluginLayout ParseBuiltIn(string id, string items) =>
            Parse(JsonNode.Parse("{\"id\":\"" + id + "\",\"items\":[" + items + "]}"), _ => null, out var error)
            ?? throw new InvalidOperationException(id + ": " + error);

        public required string Id { get; init; }
        public required IReadOnlyList<PluginLayoutItem> Items { get; init; }

        public PluginLayoutItem? Item(string key) => Items.FirstOrDefault(i => i.Key == key);

        public static bool IsBuiltIn(string name) => BuiltIn.ContainsKey(name);

        /// <summary>
        /// Um layout embutido pelo nome, ou o de um arquivo .json dentro da pasta do plugin.
        /// Null (com o motivo, em ingles, para o log) se nao existir ou nao for aceitavel.
        /// </summary>
        public static PluginLayout? Load(string name, string folder, out string? error)
        {
            error = null;
            if (name.StartsWith('$'))
            {
                if (BuiltIn.TryGetValue(name, out var known)) return known;
                error = "unknown built-in layout";
                return null;
            }
            if (name.Length > 260 || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                || PluginManifest.ResolveInside(folder, name) is not { } path)
            {
                error = "the layout must be a .json file inside the plugin folder";
                return null;
            }
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length > MaxFileBytes)
                {
                    error = "the layout file is too big";
                    return null;
                }
                var buffer = new byte[(int)stream.Length];
                stream.ReadExactly(buffer);
                var text = System.Text.Encoding.UTF8.GetString(buffer).TrimStart('﻿');
                var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                    MaxDepth = 8,
                });
                // Chave repetida so estoura na leitura: melhor aqui.
                PluginHost.Materialize(node);
                return Parse(node, value => PluginImageValue(value, folder), out error);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or ArgumentException or InvalidOperationException)
            {
                error = "the layout file could not be read";
                return null;
            }
        }

        /// <summary>
        /// O valor de um pixmap como o host o guarda: data URI, texto SVG ou o caminho
        /// absoluto de um arquivo conferido dentro da pasta. Null = nao serve. Nada de
        /// enderecos de fora. O conteudo e conferido de novo em <see cref="PluginImages"/>.
        /// </summary>
        public static string? PluginImageValue(string value, string folder)
        {
            if (value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return value;
            if (value.TrimStart().StartsWith('<')) return value;
            return value.Length > 1024 ? null : PluginManifest.ResolveInside(folder, value);
        }

        private static PluginLayout? Parse(JsonNode? node, Func<string, string?> image, out string? error)
        {
            error = null;
            if (node is not JsonObject root || root["items"] is not JsonArray list)
            {
                error = "a layout needs an items array";
                return null;
            }
            if (root["controller"] is { } controller && Text(controller) != "Encoder")
            {
                error = "the layout is not for the Encoder controller";
                return null;
            }
            if (list.Count is 0 or > MaxItems)
            {
                error = $"a layout needs 1 to {MaxItems} items";
                return null;
            }

            var items = new List<PluginLayoutItem>();
            foreach (var entry in list)
            {
                if (entry is not JsonObject item || Text(item["key"]) is not { Length: > 0 and <= MaxKeyChars } key
                    || !SafeKey.IsMatch(key) || Text(item["type"]) is not ("text" or "pixmap" or "bar" or "gbar"))
                {
                    error = "every item needs a key (letters, numbers, - and _) and a known type";
                    return null;
                }
                var type = Text(item["type"])!;
                if (items.Any(i => i.Key == key))
                {
                    error = "repeated item key: " + key;
                    return null;
                }
                if (Rect(item["rect"]) is not var (x, y, width, height))
                {
                    error = "item outside the 200x100 canvas: " + key;
                    return null;
                }
                var props = Read(type, item, image, definition: true);
                var placed = new PluginLayoutItem(key, type, x, y, width, height, props);
                // O guia: itens no mesmo zOrder nao podem se sobrepor.
                if (items.Any(i => (i.Props.ZOrder ?? 0) == (props.ZOrder ?? 0) && Overlap(i, placed)))
                {
                    error = "items overlap on the same zOrder: " + key;
                    return null;
                }
                items.Add(placed);
            }

            var id = Text(root["id"]) ?? "";
            return new PluginLayout { Id = id.Length > 100 ? id[..100] : id, Items = items };
        }

        private static bool Overlap(PluginLayoutItem a, PluginLayoutItem b) =>
            a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

        private static (int x, int y, int width, int height)? Rect(JsonNode? node)
        {
            if (node is not JsonArray { Count: 4 } array) return null;
            var v = new int[4];
            for (var i = 0; i < 4; i++)
            {
                if (Number(array[i]) is not { } n || n != Math.Floor(n) || n < 0 || n > CanvasWidth) return null;
                v[i] = (int)n;
            }
            return v[2] >= 1 && v[3] >= 1 && v[0] + v[2] <= CanvasWidth && v[1] + v[3] <= CanvasHeight
                ? (v[0], v[1], v[2], v[3]) : null;
        }

        /// <summary>
        /// As propriedades aceitas de um item. Uma propriedade invalida e ignorada sozinha;
        /// as outras valem. <paramref name="image"/> confere o valor de um pixmap.
        /// </summary>
        public static PluginItemProps Read(string type, JsonObject source, Func<string, string?> image,
            bool definition = false)
        {
            var bar = type is "bar" or "gbar";
            var text = type == "text";
            var font = text ? source["font"] as JsonObject : null;
            double? min = null, max = null;
            if (bar && source["range"] is JsonObject range && Number(range["min"]) is { } low
                && Number(range["max"]) is { } high && high > low)
                (min, max) = (low, high);

            string? value = null;
            if (text) value = TextValue(source["value"]);
            else if (type == "pixmap" && Text(source["value"]) is { } raw)
                // Vazio = voltar ao padrao.
                value = raw.Length == 0 ? "" : image(raw);

            var opacity = Number(source["opacity"]);
            return new PluginItemProps
            {
                Background = Paint(source["background"]),
                Enabled = source["enabled"] is JsonValue e && e.TryGetValue(out bool enabled) ? enabled : null,
                Opacity = opacity is >= 0 and <= 1 ? Math.Round(opacity.Value, 1) : null,
                ZOrder = Whole(source["zOrder"], 0, 700),
                Value = value,
                Number = bar ? Number(source["value"]) : null,
                Min = min,
                Max = max,
                Subtype = bar ? Whole(source["subtype"], 0, 4) : null,
                BorderWidth = bar ? Whole(source["border_w"], 0, 20) : null,
                BarHeight = type == "gbar" ? Whole(source["bar_h"], 1, CanvasHeight) : null,
                BarBackground = bar ? Paint(source["bar_bg_c"]) : null,
                BarFill = bar ? Paint(source["bar_fill_c"]) : null,
                BarBorder = bar ? Solid(Text(source["bar_border_c"])) : null,
                Color = text ? Solid(Text(source["color"])) : null,
                Alignment = text && Text(source["alignment"]) is "left" or "center" or "right"
                    ? Text(source["alignment"]) : null,
                FontSize = font == null ? null : Whole(font["size"], 1, CanvasHeight),
                FontWeight = font == null ? null : Whole(font["weight"], 100, 1000),
                Overflow = text && Text(source["text-overflow"]) is "clip" or "ellipsis" or "fade"
                    ? Text(source["text-overflow"]) : null,
            };
        }

        /// <summary>O texto de um item: sem caracteres de controle (menos a quebra de linha) e limitado.</summary>
        public static string? TextValue(JsonNode? node)
        {
            var text = Text(node) ?? (Number(node) is { } n ? n.ToString("0.##########", CultureInfo.InvariantCulture) : null);
            return text == null ? null : CleanText(text, MaxTextChars);
        }

        public static string CleanText(string text, int max)
        {
            var clean = new string(text.Where(c => c == '\n' || !char.IsControl(c)).Take(max).ToArray());
            // Nao cortar um par de substitutos no meio.
            return clean.Length > 0 && char.IsHighSurrogate(clean[^1]) ? clean[..^1] : clean;
        }

        /// <summary>
        /// Uma cor ("#rgb", "#rrggbb", um nome ou "transparent") normalizada para "#rrggbb"
        /// ou "transparent". Null para o resto: nada de url(), funcoes ou enderecos.
        /// </summary>
        public static string? Solid(string? color)
        {
            if (color == null || color.Length > 25) return null;
            if (Hex.IsMatch(color))
            {
                var digits = color[1..].ToLowerInvariant();
                return "#" + (digits.Length == 3 ? string.Concat(digits.Select(c => new string(c, 2))) : digits);
            }
            if (!ColorName.IsMatch(color)) return null;
            var named = System.Drawing.Color.FromName(color);
            if (!named.IsKnownColor || named.IsSystemColor) return null;
            return named.A == 0 ? "transparent"
                : string.Create(CultureInfo.InvariantCulture, $"#{named.R:x2}{named.G:x2}{named.B:x2}");
        }

        // Uma cor ou um degrade "0:cor,0.5:cor,1:cor".
        private static string? Paint(JsonNode? node)
        {
            if (Text(node) is not { Length: <= MaxColorChars } value) return null;
            if (!value.Contains(':')) return Solid(value.Trim());
            var parts = value.Split(',');
            if (parts.Length > MaxGradientStops) return null;
            var stops = new List<(double offset, string color)>();
            foreach (var part in parts)
            {
                var pair = part.Split(':');
                if (pair.Length != 2
                    || !double.TryParse(pair[0].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var offset)
                    || offset > 1 || Solid(pair[1].Trim()) is not { } color)
                    return null;
                stops.Add((offset, color));
            }
            return string.Join(",", stops.OrderBy(s => s.offset)
                .Select(s => s.offset.ToString("0.###", CultureInfo.InvariantCulture) + ":" + s.color));
        }

        private static string? Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        private static double? Number(JsonNode? node)
        {
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return null;
            // O valor pode ter sido criado em codigo (int) ou lido de um texto (double).
            return double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && double.IsFinite(n) && Math.Abs(n) <= MaxMagnitude ? n : null;
        }

        private static int? Whole(JsonNode? node, int min, int max) =>
            Number(node) is { } n && n >= min && n <= max ? (int)Math.Round(n) : null;
    }
}
