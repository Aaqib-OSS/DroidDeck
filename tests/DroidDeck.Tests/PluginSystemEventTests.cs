using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DroidDeck.Models;
using DroidDeck.Plugins;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>ApplicationsToMonitor, systemDidWakeUp e deviceDidChange.</summary>
    public class PluginSystemEventTests
    {
        private static byte[] Monitoring(string monitor) => PluginZip.Build(PluginZip.Files(
            PluginZip.Manifest().Replace("\"Actions\": [",
                "\"ApplicationsToMonitor\": " + monitor + ",\n  \"Actions\": [")));

        private static async Task<PluginRig> RigAsync(string monitor)
        {
            var rig = await PluginRig.StartedAsync(install: false);
            await rig.InstallAsync(Monitoring(monitor));
            return rig;
        }

        private static string[] Applications(FakePlugin plugin) => plugin.Received
            .Where(m => ((string)m["event"]!).StartsWith("applicationDid", StringComparison.Ordinal))
            .Select(m => (string)m["event"]! + ":" + (string?)m["payload"]!["application"]).ToArray();

        [Fact]
        public async Task Aplicativos_SoOsDeclarados_ComONomeDoManifest()
        {
            await using var rig = await RigAsync(
                "{ \"windows\": [\"Obs64.EXE\", \"Elgato Wave Link.exe\"], \"mac\": [\"com.apple.mail\"] }");
            // Ja aberto quando o plugin sobe.
            rig.Processes.Set("obs64", "chrome", "segredo");
            rig.Save(PluginRig.Button("b1"));
            var plugin = await rig.AppearedAsync(PluginRig.Context("b1"));
            await rig.UntilAsync(() => Applications(plugin).Length == 1, "the running one");

            rig.Processes.Set("obs64", "elgato wave link", "outro");
            await rig.UntilAsync(() => Applications(plugin).Length == 2, "the launch");
            rig.Processes.Set("elgato wave link");
            await rig.UntilAsync(() => Applications(plugin).Length == 3, "the end");
            await Task.Delay(150);

            Assert.Equal(new[]
            {
                "applicationDidLaunch:Obs64.EXE",
                "applicationDidLaunch:Elgato Wave Link.exe",
                "applicationDidTerminate:Obs64.EXE",
            }, Applications(plugin));
            var everything = string.Concat(plugin.Received.Select(m => m.ToJsonString()));
            Assert.DoesNotContain("chrome", everything);
            Assert.DoesNotContain("segredo", everything);
        }

        [Fact]
        public async Task SemAplicativosDeclarados_OsProcessosNemSaoLidos()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            await rig.AppearedAsync(PluginRig.Context("b1"));
            await Task.Delay(200);

            Assert.Equal(0, rig.Processes.Reads);
        }

        [Fact]
        public async Task SemPluginRodando_OsProcessosNaoSaoLidos_EOReinicioAvisaDeNovo()
        {
            await using var rig = await RigAsync("{ \"windows\": [\"obs64.exe\"] }");
            rig.Processes.Set("obs64");
            await Task.Delay(150);
            Assert.Equal(0, rig.Processes.Reads);

            rig.Save(PluginRig.Button("b1"));
            var first = await rig.AppearedAsync(PluginRig.Context("b1"));
            await rig.UntilAsync(() => Applications(first).Length == 1, "the first");
            rig.Manager.Restart(PluginZip.Id);
            await rig.UntilAsync(() => rig.Launcher.Launched.Count == 2 && Applications(rig.Launcher.Current).Length == 1,
                "the restarted plugin");

            await rig.Manager.SetPluginEnabledAsync(PluginZip.Id, false);
            var reads = rig.Processes.Reads;
            await Task.Delay(150);
            Assert.Equal(reads, rig.Processes.Reads);
        }

        [Fact]
        public void Manifest_NomesDeAplicativoInvalidosOuDemais_Ficam_De_Fora()
        {
            using var plugin = new TempPlugin();
            var many = string.Join(",", Enumerable.Range(0, 50).Select(i => $"\"app{i}.exe\""));
            plugin.Write("manifest.json",
                "{ \"UUID\": \"com.example.fake\", \"CodePath\": \"bin/plugin.js\", \"Actions\": [ { \"UUID\": \"a\" } ], " +
                "\"ApplicationsToMonitor\": { \"windows\": [\"\", \".exe\", \"C:\\\\x\\\\a.exe\", \"a/b\", \"*\", 5, \"" +
                new string('a', 200) + "\", \"Dup.exe\", \"dup\", " + many + "] } }");

            var names = PluginManifest.Load(plugin.Folder).ApplicationsToMonitor;

            Assert.Equal(32, names.Count);
            Assert.Equal("Dup.exe", names[0]);
            Assert.Equal("app0.exe", names[1]);
        }

        [Fact]
        public async Task AcordarOPc_AvisaUmaVez_SoComOsPluginsLigados()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var plugin = await rig.AppearedAsync(PluginRig.Context("b1"));

            rig.Power.Wake();

            await rig.UntilAsync(() => plugin.Events("systemDidWakeUp").Count == 1, "the wake up");
            await Task.Delay(100);
            Assert.Single(plugin.Events("systemDidWakeUp"));
            Assert.Single(plugin.Events("willAppear"));

            await rig.Manager.SetEnabledAsync(false);
            Assert.False(rig.Power.Watched);
        }

        [Fact]
        public async Task MudarAGrade_MandaDeviceDidChange_SoQuandoMuda()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);

            rig.Profiles.SaveLayout(new DeviceLayout { Rows = 3, Columns = 5 });
            rig.Profiles.SaveLayout(new DeviceLayout { Rows = 4, Columns = 7 });
            await rig.UntilAsync(() => plugin.Events("deviceDidChange").Count == 1, "the change");
            rig.Profiles.SaveLayout(new DeviceLayout { Rows = 4, Columns = 7 });
            await Task.Delay(150);

            Assert.Single(plugin.Events("deviceDidChange"));
            Assert.Empty(plugin.Events("deviceDidDisconnect"));
            var change = plugin.Last("deviceDidChange");
            Assert.Equal("droiddeck-virtual", (string?)change["device"]);
            Assert.Equal(7, (int)change["deviceInfo"]!["size"]!["columns"]!);
            Assert.Equal(4, (int)change["deviceInfo"]!["size"]!["rows"]!);
        }
    }
}
