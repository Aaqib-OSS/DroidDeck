using System.Text.Json;
using System.Text.RegularExpressions;
using DroidDeck.Lib;

namespace DroidDeck.Plugins
{
    /// <summary>Por que um plugin nao pode ser carregado. A mensagem e mostrada ao usuario.</summary>
    public sealed class PluginManifestException : LocalizedException
    {
        public PluginManifestException(string pt, params (string key, object? value)[] args) : base(pt, args) { }
    }

    public enum PluginRuntime { Node, Native }

    /// <summary>
    /// O objeto "Encoder" de uma acao: como ela aparece num dial. Os caminhos de imagem vem
    /// sem extensao, como no resto do manifest; Layout e o nome de um embutido ou um .json.
    /// </summary>
    public sealed record PluginManifestEncoder(
        string? Layout = null, string? Icon = null, string? Background = null, PluginDialTriggers? Triggers = null);

    /// <summary>
    /// O que cada gesto de um dial faz, nas palavras do plugin (TriggerDescription). Nulo =
    /// o plugin nao descreveu.
    /// </summary>
    public sealed record PluginDialTriggers(
        string? Rotate = null, string? Push = null, string? Touch = null, string? LongTouch = null)
    {
        public const int MaxChars = 100;

        public static PluginDialTriggers? Of(string? rotate, string? push, string? touch, string? longTouch)
        {
            static string? Clean(string? text) => string.IsNullOrWhiteSpace(text)
                ? null : PluginLayout.CleanText(text.Replace('\n', ' '), MaxChars).Trim();
            var triggers = new PluginDialTriggers(Clean(rotate), Clean(push), Clean(touch), Clean(longTouch));
            return triggers == new PluginDialTriggers() ? null : triggers;
        }
    }

    /// <summary>Um estado de uma acao, como o manifest o declara: o visual inicial da tecla.</summary>
    public sealed record PluginManifestState(
        string? Image = null, string? Title = null, bool ShowTitle = true,
        string? TitleAlignment = null, string? TitleColor = null, int? FontSize = null, string? Name = null);

    /// <summary>
    /// Um perfil que vem com o plugin (manifest "Profiles"). Name e o caminho do
    /// .streamDeckProfile na pasta dele, sem a extensao: e o nome usado no switchToProfile.
    /// </summary>
    public sealed record PluginManifestProfile(string Name, int? DeviceType);

    public sealed record PluginManifestAction(string Uuid, string Name, int StateCount)
    {
        public string? Icon { get; init; }
        public string? Tooltip { get; init; }
        /// <summary>"Keypad", "Encoder"... Sem a lista no manifest, vale so "Keypad".</summary>
        public IReadOnlyList<string> Controllers { get; init; } = new[] { "Keypad" };
        public IReadOnlyList<PluginManifestState> States { get; init; } = new[] { new PluginManifestState() };
        public bool DisableAutomaticStates { get; init; }
        public string? PropertyInspectorPath { get; init; }
        public bool VisibleInActionsList { get; init; } = true;
        /// <summary>A acao pode ser passo de multi-acao (o padrao do manifest e sim).</summary>
        public bool SupportedInMultiActions { get; init; } = true;

        public PluginManifestEncoder Encoder { get; init; } = new();

        public bool SupportsKeys => Controllers.Contains("Keypad", StringComparer.OrdinalIgnoreCase);

        /// <summary>Pode ser colocada num dial (Stream Deck +).</summary>
        public bool SupportsDial => Controllers.Contains("Encoder", StringComparer.OrdinalIgnoreCase);

        public bool Supports(bool dial) => dial ? SupportsDial : SupportsKeys;

        public PluginManifestState State(int index) =>
            index >= 0 && index < States.Count ? States[index] : new PluginManifestState();
    }

    /// <summary>O pedaco do manifest.json de um plugin do Stream Deck que o host usa.</summary>
    public sealed class PluginManifest
    {
        private const long MaxManifestBytes = 1024 * 1024;
        private const int MaxActions = 500;
        private const int MaxStates = 16;
        private const int MaxApplications = 32;
        private const int MaxApplicationName = 120;
        private const int MaxProfiles = 20;

        private static readonly Regex SafeId = new(@"\A[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*\z");
        private static readonly Regex ReservedName =
            new(@"\A(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|\z)", RegexOptions.IgnoreCase);

        public required string Folder { get; init; }
        public required string Uuid { get; init; }
        public required string Name { get; init; }
        public required string Version { get; init; }
        public string Author { get; init; } = "";
        public string Description { get; init; } = "";
        public string? Icon { get; init; }
        public required PluginRuntime Runtime { get; init; }
        /// <summary>Caminho absoluto, ja conferido: existe e fica dentro de <see cref="Folder"/>.</summary>
        public required string EntryPoint { get; init; }
        /// <summary>Nodejs.Version pedido pelo plugin ("20", "24"...), se houver.</summary>
        public string? NodeVersion { get; init; }
        public required IReadOnlyList<PluginManifestAction> Actions { get; init; }
        /// <summary>ApplicationsToMonitor.windows: nomes de executavel, como o manifest os escreve.</summary>
        public IReadOnlyList<string> ApplicationsToMonitor { get; init; } = Array.Empty<string>();

        public IReadOnlyList<PluginManifestProfile> Profiles { get; init; } = Array.Empty<PluginManifestProfile>();

        public PluginManifestAction? Action(string uuid) => Actions.FirstOrDefault(a => a.Uuid == uuid);

        /// <summary>O id vira nome de pasta e de arquivo: so um conjunto fechado de caracteres.</summary>
        public static bool IsSafeId(string? id) =>
            id is { Length: > 0 and <= 100 } && SafeId.IsMatch(id) && !ReservedName.IsMatch(id);

        public static PluginManifest Load(string folder)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var file = new FileInfo(Path.Combine(root, "manifest.json"));
            if (!file.Exists) throw new PluginManifestException("O plugin não tem manifest.json.");
            if (file.Length > MaxManifestBytes) throw new PluginManifestException("O manifest.json do plugin é grande demais.");

            // ReadAllText descarta o BOM, que o JsonDocument nao aceita.
            var text = File.ReadAllText(file.FullName);
            // Plugins protegidos (DRM do Marketplace) trazem o manifest cifrado: nem texto e.
            var start = text.AsSpan().TrimStart();
            if (start.Length > 0 && start[0] is not ('{' or '[' or '/') && text.Any(c => c is '\0' or '�'))
                throw Protected();

            try
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
                return Parse(root, doc.RootElement);
            }
            catch (JsonException)
            {
                throw new PluginManifestException("O manifest.json do plugin não é um JSON válido.");
            }
            catch (InvalidOperationException ex) when (ex is not LocalizedException)
            {
                // Escape de surrogate solto num texto.
                throw new PluginManifestException("O manifest.json do plugin não é um JSON válido.");
            }
        }

        internal static PluginManifestException Protected() => new(
            "Este plugin é protegido (criptografado). O DroidDeck não abre plugins protegidos.");

        private static PluginManifest Parse(string root, JsonElement json)
        {
            if (json.ValueKind != JsonValueKind.Object)
                throw new PluginManifestException("O manifest.json do plugin não é um JSON válido.");

            if (json.TryGetProperty("OS", out var os) && os.ValueKind == JsonValueKind.Array
                && !os.EnumerateArray().Any(o => Text(o, "Platform") == "windows"))
                throw new PluginManifestException("O plugin não tem suporte a Windows.");

            var codePath = Text(json, "CodePathWin") ?? Text(json, "CodePath")
                ?? throw new PluginManifestException("O manifest.json do plugin não diz qual arquivo executar (CodePath).");

            var extension = Path.GetExtension(codePath).ToLowerInvariant();
            if (extension is ".html" or ".htm")
                throw new PluginManifestException(
                    "Este plugin usa o formato antigo em HTML, que o DroidDeck não suporta.");

            var entry = ResolveInside(root, codePath)
                ?? throw new PluginManifestException(
                    "O CodePath do plugin precisa ser um arquivo existente dentro da pasta dele: {path}", ("path", Cut(codePath, 120)));

            // Lista fechada: .bat/.cmd passam pelo cmd.exe (interpretacao de shell).
            var runtime = extension switch
            {
                ".js" or ".mjs" or ".cjs" => PluginRuntime.Node,
                ".exe" => PluginRuntime.Native,
                _ => throw new PluginManifestException(
                    "Tipo de plugin não suportado ({type}): só Node.js e .exe.", ("type", Cut(extension, 20))),
            };

            var inspector = Text(json, "PropertyInspectorPath");
            var actions = new List<PluginManifestAction>();
            if (json.TryGetProperty("Actions", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var action in list.EnumerateArray())
                {
                    var uuid = Text(action, "UUID") ?? throw new PluginManifestException("Uma ação do plugin não tem UUID.");
                    if (uuid.Length > 200 || uuid.Any(char.IsControl))
                        throw new PluginManifestException("Uma ação do plugin tem um UUID inválido.");
                    if (actions.Count >= MaxActions || actions.Any(a => a.Uuid == uuid))
                        throw new PluginManifestException("O plugin declara ações demais ou repetidas.");
                    actions.Add(ParseAction(action, uuid, inspector));
                }
            }
            if (actions.Count == 0) throw new PluginManifestException("O plugin não declara nenhuma ação.");

            var folderName = Path.GetFileName(root);
            if (folderName.EndsWith(".sdPlugin", StringComparison.OrdinalIgnoreCase))
                folderName = folderName[..^".sdPlugin".Length];

            return new PluginManifest
            {
                Folder = root,
                // Manifests antigos nao tem UUID: vale o nome da pasta.
                Uuid = Text(json, "UUID") ?? folderName,
                Name = Cut(Text(json, "Name") ?? folderName, 100),
                Version = Cut(Text(json, "Version") ?? "0.0.0.0", 40),
                Author = Cut(Text(json, "Author") ?? "", 100),
                Description = Cut(Text(json, "Description") ?? "", 500),
                Icon = Text(json, "Icon"),
                Runtime = runtime,
                EntryPoint = entry,
                NodeVersion = json.TryGetProperty("Nodejs", out var node) ? Text(node, "Version") : null,
                Actions = actions,
                ApplicationsToMonitor = ParseApplications(json),
                Profiles = ParseProfiles(json),
            };
        }

        // Se o arquivo existe (dentro da pasta) so e conferido na hora de instalar.
        private static IReadOnlyList<PluginManifestProfile> ParseProfiles(JsonElement json)
        {
            if (!json.TryGetProperty("Profiles", out var list) || list.ValueKind != JsonValueKind.Array)
                return Array.Empty<PluginManifestProfile>();
            return list.EnumerateArray()
                .Select(p => (name: Text(p, "Name"), element: p))
                .Where(p => p.name is { Length: <= 200 } && !p.name.Any(char.IsControl))
                .DistinctBy(p => p.name)
                .Take(MaxProfiles)
                .Select(p => new PluginManifestProfile(p.name!,
                    p.element.TryGetProperty("DeviceType", out var type) && type.ValueKind == JsonValueKind.Number
                        && type.TryGetInt32(out var device) ? device : null))
                .ToList();
        }

        // So nomes de arquivo: um caminho nao casa com nome de processo.
        private static IReadOnlyList<string> ParseApplications(JsonElement json)
        {
            if (!json.TryGetProperty("ApplicationsToMonitor", out var monitor) || monitor.ValueKind != JsonValueKind.Object
                || !monitor.TryGetProperty("windows", out var list) || list.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();
            return list.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()!)
                .Where(n => n.Length <= MaxApplicationName && ProcessSnapshot.Normalize(n).Length > 0
                    && !n.Any(c => char.IsControl(c) || c is '\\' or '/' or ':' or '*' or '?'))
                .DistinctBy(ProcessSnapshot.Normalize)
                .Take(MaxApplications)
                .ToList();
        }

        private static PluginManifestAction ParseAction(JsonElement action, string uuid, string? pluginInspector)
        {
            var states = new List<PluginManifestState>();
            if (action.TryGetProperty("States", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var state in list.EnumerateArray().Take(MaxStates))
                {
                    var title = Text(state, "Title");
                    states.Add(new PluginManifestState(
                        Text(state, "Image"),
                        title == null ? null : Cut(title, 128),
                        Flag(state, "ShowTitle", true),
                        Text(state, "TitleAlignment") is "top" or "middle" or "bottom" ? Text(state, "TitleAlignment") : null,
                        Text(state, "TitleColor") is { } color && Regex.IsMatch(color, @"\A#[0-9A-Fa-f]{6}\z") ? color : null,
                        state.ValueKind == JsonValueKind.Object && state.TryGetProperty("FontSize", out var size)
                            && size.ValueKind == JsonValueKind.Number && size.TryGetDouble(out var pt) && pt is >= 1 and <= 72
                            ? (int)pt : null,
                        Text(state, "Name") is { } stateName ? Cut(stateName, 60) : null));
                }
            }
            if (states.Count == 0) states.Add(new PluginManifestState());

            var controllers = new List<string>();
            if (action.TryGetProperty("Controllers", out var c) && c.ValueKind == JsonValueKind.Array)
                controllers.AddRange(c.EnumerateArray().Take(8)
                    .Where(v => v.ValueKind == JsonValueKind.String).Select(v => Cut(v.GetString()!, 20)));
            if (controllers.Count == 0) controllers.Add("Keypad");

            var encoder = new PluginManifestEncoder();
            if (action.TryGetProperty("Encoder", out var dial) && dial.ValueKind == JsonValueKind.Object)
            {
                PluginDialTriggers? triggers = null;
                if (dial.TryGetProperty("TriggerDescription", out var t) && t.ValueKind == JsonValueKind.Object)
                    triggers = PluginDialTriggers.Of(Text(t, "Rotate"), Text(t, "Push"), Text(t, "Touch"),
                        Text(t, "LongTouch"));
                encoder = new PluginManifestEncoder(
                    Text(dial, "layout") is { Length: <= 260 } layout ? layout : null,
                    Text(dial, "Icon"), Text(dial, "background"), triggers);
            }

            return new PluginManifestAction(uuid, Cut(Text(action, "Name") ?? uuid, 100), states.Count)
            {
                Encoder = encoder,
                Icon = Text(action, "Icon"),
                Tooltip = Text(action, "Tooltip") is { } tip ? Cut(tip, 300) : null,
                Controllers = controllers,
                States = states,
                DisableAutomaticStates = Flag(action, "DisableAutomaticStates", false),
                PropertyInspectorPath = Text(action, "PropertyInspectorPath") ?? pluginInspector,
                VisibleInActionsList = Flag(action, "VisibleInActionsList", true),
                SupportedInMultiActions = Flag(action, "SupportedInMultiActions", true),
            };
        }

        private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

        private static bool Flag(JsonElement obj, string name, bool fallback) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
            && v.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? v.GetBoolean() : fallback;

        private static string? Text(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString() : null;

        /// <summary>
        /// Caminho absoluto de um arquivo relativo a pasta do plugin, ou null se nao existir ou
        /// puder sair dela: caminho absoluto, "..", "x:stream" ou link/juncao no meio.
        /// </summary>
        internal static string? ResolveInside(string folder, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || relative.Contains('\0')) return null;
            if (Path.IsPathRooted(relative)) return null;
            if (relative.Split('/', '\\').Any(part => part.Trim() == "..")) return null;

            try
            {
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                var full = Path.GetFullPath(Path.Combine(root, relative));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
                if (!File.Exists(full)) return null;

                for (var path = full; path.Length > root.Length; path = Path.GetDirectoryName(path)!)
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;

                return full;
            }
            catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
