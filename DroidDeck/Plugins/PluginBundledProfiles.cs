using System.IO.Compression;
using System.Text.Json.Nodes;
using DroidDeck.Lib;
using DroidDeck.Models;
using DroidDeck.Services;

namespace DroidDeck.Plugins
{
    /// <summary>As configuracoes que um botao de um perfil que veio com o plugin ja traz.</summary>
    internal sealed record BundledInstance(string ButtonId, string ActionUuid, JsonObject Settings, int State);

    /// <param name="Pages">Os ids dos perfis que sao paginas (a ordem do "page" do switchToProfile).</param>
    internal sealed record BundledProfileContent(
        List<DeckProfile> Profiles, List<string> Pages, List<BundledInstance> Instances, int Skipped);

    /// <summary>
    /// Le um .streamDeckProfile que veio com um plugin (manifest "Profiles"). O arquivo e
    /// conteudo de terceiros, e quem o instala esta confiando no PLUGIN, nao no arquivo: dos
    /// botoes dele so ficam as acoes do proprio plugin e a navegacao entre as paginas do mesmo
    /// arquivo (pastas e voltar). Atalhos, abrir programa, multi-acoes e o resto ficam so com o
    /// titulo e a imagem, sem acao. Os perfis sao sempre novos: nada do usuario e lido,
    /// sobrescrito ou apontado.
    /// </summary>
    internal static class PluginBundledProfiles
    {
        public const string Extension = ".streamDeckProfile";
        private const int MaxEntries = 2000;
        private const long MaxUnpackedBytes = 100L * 1024 * 1024;
        private const int MaxProfiles = 40;

        private static LocalizedException Unreadable() =>
            new("Não foi possível ler este perfil do plugin.");

        /// <summary>O arquivo dentro da pasta do plugin, ou null.</summary>
        public static string? Locate(PluginManifest manifest, PluginManifestProfile profile) =>
            PluginManifest.ResolveInside(manifest.Folder, profile.Name + Extension);

        public static BundledProfileContent Read(PluginManifest manifest, string pluginId, string file, int rows, int columns)
        {
            var instances = new List<BundledInstance>();
            StreamDeckImport.Result result;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > StreamDeckImport.MaxSize) throw Unreadable();
                ZipGuard.CheckDirectory(stream, MaxEntries, Unreadable, Unreadable, Unreadable);
                stream.Position = 0;
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
                    if (zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes) throw Unreadable();
                stream.Position = 0;
                result = StreamDeckImport.Read(stream, rows, columns,
                    (action, childProfile, button) => Map(manifest, pluginId, action, childProfile, button, instances));
            }
            catch (Exception ex) when (ex is not LocalizedException)
            {
                // Qualquer coisa que um arquivo torto cause (JSON, tipos trocados, zip, disco).
                throw Unreadable();
            }
            if (result.Profiles.Count > MaxProfiles) throw Unreadable();

            Sanitize(result.Profiles, manifest, pluginId);
            var kept = result.Profiles.SelectMany(p => p.Buttons)
                .Where(b => PluginManager.IsPluginAction(b.Action)).Select(b => b.Id).ToHashSet();
            instances.RemoveAll(i => !kept.Contains(i.ButtonId));
            return new BundledProfileContent(result.Profiles, result.Pages, instances, result.Unsupported.Count);
        }

        private static DeckAction? Map(PluginManifest manifest, string pluginId, JsonObject action,
            Func<string?, string?> childProfile, DeckButton button, List<BundledInstance> instances)
        {
            var uuid = Text(action["UUID"]) ?? "";
            if (uuid.Equals("com.elgato.streamdeck.profile.openchild", StringComparison.OrdinalIgnoreCase))
                return childProfile(Text(action["Settings"]?["ProfileUUID"])) is { } id
                    ? new DeckAction { Type = "open_profile", Parameters = new() { ["profileId"] = id } }
                    : null;
            if (uuid.Equals("com.elgato.streamdeck.profile.backtoparent", StringComparison.OrdinalIgnoreCase))
                return new DeckAction { Type = "back" };

            var declared = manifest.Actions.FirstOrDefault(a => a.Uuid.Equals(uuid, StringComparison.OrdinalIgnoreCase));
            if (declared is not { SupportsKeys: true }) return null;

            var settings = action["Settings"] as JsonObject;
            PluginHost.Materialize(settings);
            if (settings == null || !PluginHost.Fits(settings, new PluginHostOptions().MaxSettingsBytes))
                settings = new JsonObject();
            var state = action["State"] is JsonValue v && v.TryGetValue(out int s) && s >= 0 && s < declared.StateCount ? s : 0;
            instances.Add(new BundledInstance(button.Id, declared.Uuid, (JsonObject)settings.DeepClone(), state));
            return new DeckAction
            {
                Type = PluginManager.ActionType,
                Parameters = new()
                {
                    [PluginManager.PluginParameter] = pluginId,
                    [PluginManager.ActionParameter] = declared.Uuid,
                },
            };
        }

        /// <summary>
        /// A ultima conferencia, sem confiar em quem montou os botoes: so ficam a acao de toque
        /// que e do proprio plugin ou navegacao dentro destes perfis. Os outros gestos, dois
        /// estados, botao de informacao e troca automatica por aplicativo nunca ficam.
        /// </summary>
        internal static void Sanitize(IReadOnlyList<DeckProfile> profiles, PluginManifest manifest, string pluginId)
        {
            var own = profiles.Select(p => p.Id).ToHashSet();
            foreach (var profile in profiles)
            {
                profile.AutoSwitchApps = null;
                profile.IsDefault = false;
                foreach (var button in profile.Buttons)
                {
                    if (!Allowed(button.Action, own, manifest, pluginId)) button.Action = null;
                    button.LongPressAction = null;
                    button.DoubleTapAction = null;
                    button.ActiveAction = null;
                    button.Toggle = false;
                    button.DynamicType = null;
                    button.DynamicParameters = null;
                }
            }
        }

        private static bool Allowed(DeckAction? action, HashSet<string> own, PluginManifest manifest, string pluginId)
        {
            if (action == null) return false;
            var parameters = action.Parameters;
            return action.Type switch
            {
                "back" => parameters.Count == 0,
                "open_profile" => parameters.Count == 1 && parameters.TryGetValue("profileId", out var id) && own.Contains(id),
                PluginManager.ActionType => parameters.Count == 2
                    && parameters.GetValueOrDefault(PluginManager.PluginParameter) == pluginId
                    && manifest.Action(parameters.GetValueOrDefault(PluginManager.ActionParameter) ?? "") is { SupportsKeys: true },
                _ => false,
            };
        }

        private static string? Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }
}
