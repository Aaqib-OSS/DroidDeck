using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DroidDeck.Plugins;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>getResources / setResources / didReceiveResources: textos guardados com a instancia.</summary>
    public class PluginResourcesTests
    {
        private static JsonObject Many(int count, int size = 1)
        {
            var map = new JsonObject();
            for (var i = 0; i < count; i++) map["f" + i] = new string('a', size);
            return map;
        }

        [Fact]
        public void Limites_SoTextos_EmQuantidadeETamanho()
        {
            Assert.NotNull(PluginResources.Read(new JsonObject()));
            Assert.NotNull(PluginResources.Read(Many(32, 400)));
            Assert.NotNull(PluginResources.Read(new JsonObject { [new string('k', 128)] = new string('v', 1024) }));

            Assert.Null(PluginResources.Read(null));
            Assert.Null(PluginResources.Read(new JsonArray("a")));
            Assert.Null(PluginResources.Read(Many(33)));
            // Cada item cabe, o conjunto nao.
            Assert.Null(PluginResources.Read(Many(32, 600)));
            Assert.Null(PluginResources.Read(new JsonObject { [new string('k', 129)] = "v" }));
            Assert.Null(PluginResources.Read(new JsonObject { [""] = "v" }));
            Assert.Null(PluginResources.Read(new JsonObject { ["k"] = new string('v', 1025) }));
            Assert.Null(PluginResources.Read(new JsonObject { ["k"] = 5 }));
            Assert.Null(PluginResources.Read(new JsonObject { ["k"] = null }));
            Assert.Null(PluginResources.Read(new JsonObject { ["k"] = new JsonObject() }));
        }

        private static JsonObject Command(string name, string context, JsonObject? payload = null, string? id = null)
        {
            var command = new JsonObject { ["event"] = name, ["context"] = context };
            if (payload != null) command["payload"] = payload;
            if (id != null) command["id"] = id;
            return command;
        }

        private static string Resources(JsonObject message) => message["payload"]!["resources"]!.ToJsonString();

        [Fact]
        public async Task DoPlugin_SaoGuardados_VoltamNosEventos_ECopiadosComOBotao()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            var store = rig.Manager.Store(PluginZip.Id);

            await plugin.SendAsync(Command("setResources", context, new JsonObject { ["audio"] = "C:\\som.wav" }));
            // Invalido: o que estava continua.
            await plugin.SendAsync(Command("setResources", context, new JsonObject { ["audio"] = 1 }));
            await plugin.SendAsync(Command("setResources", "outro-contexto", new JsonObject { ["x"] = "y" }));
            await plugin.SendAsync(Command("getResources", context, id: "r1"));
            await rig.UntilAsync(() => plugin.Events("didReceiveResources").Count == 1, "the reply");

            var reply = plugin.Last("didReceiveResources");
            Assert.Equal("r1", (string?)reply["id"]);
            Assert.Equal("{\"audio\":\"C:\\\\som.wav\"}", Resources(reply));
            Assert.Equal("C:\\som.wav", (string?)store.Get(context)!.Resources["audio"]);
            Assert.Empty(store.Get(context)!.Settings);

            rig.Press("b1");
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "the press");
            Assert.Contains("som.wav", Resources(plugin.Last("keyDown")));

            Assert.Equal(DroidDeck.Services.StreamDeckConfigService.CopyButtonResult.Ok,
                rig.Profiles.CopyButton(PluginRig.ProfileId, "b1", PluginRig.ProfileId, 2, 4, move: false));
            var copy = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.Single(b => b.Row == 2).Id;
            await rig.UntilAsync(() => plugin.Events("willAppear").Count == 2, "the copy");
            Assert.Contains("som.wav", Resources(plugin.Last("willAppear", PluginRig.Context(copy))));

            // Reiniciado: vem do disco (cifrado).
            await rig.StopAsync();
            Assert.DoesNotContain("som.wav", File.ReadAllText(rig.DataFile));
            var launched = rig.Launcher.Launched.Count;
            await rig.StartAsync();
            await rig.UntilAsync(() => rig.Launcher.Launched.Count > launched, "the new process");
            await rig.AppearedAsync(context);
            Assert.Contains("som.wav", Resources(rig.Launcher.Current.Last("willAppear", context)));
        }

        [Fact]
        public async Task DaTelaDeConfiguracao_ChegamAoPlugin_ENadaEEntregueAPartirDeles()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            var outside = Path.Combine(rig.Root, "fora.txt");
            File.WriteAllText(outside, "conteudo-que-nao-sai");
            await using var inspector = await FakeInspector.OpenAsync(await rig.OpenAsync());

            await inspector.CommandAsync("setResources", new JsonObject { ["f"] = outside }, id: "s1");
            await rig.UntilAsync(() => plugin.Events("didReceiveResources").Count == 1, "the plugin event");
            await rig.UntilAsync(() => inspector.Count("didReceiveResources") == 1, "the reply");

            // Sem id, como o evento do Stream Deck para uma mudanca feita na tela.
            Assert.Null(plugin.Last("didReceiveResources")["id"]);
            Assert.Equal(outside, (string?)plugin.Last("didReceiveResources")["payload"]!["resources"]!["f"]);
            Assert.Equal(outside, (string?)inspector.Last("didReceiveResources")!["payload"]!["resources"]!["f"]);
            Assert.DoesNotContain(inspector.Received, m => m.ToJsonString().Contains("conteudo-que-nao-sai"));
            Assert.DoesNotContain(plugin.Received, m => m.ToJsonString().Contains("conteudo-que-nao-sai"));

            // O plugin muda: a tela aberta fica sabendo.
            await plugin.SendAsync(Command("setResources", context, new JsonObject { ["g"] = "do-plugin" }));
            await rig.UntilAsync(() => inspector.Count("didReceiveResources") == 2, "the change");
            Assert.Equal("{\"g\":\"do-plugin\"}", Resources(inspector.Last("didReceiveResources")!));

            // Grande demais ou com outro tipo: ignorado.
            await inspector.CommandAsync("setResources", Many(40));
            await inspector.CommandAsync("setResources", new JsonObject { ["f"] = new JsonArray() });
            await inspector.CommandAsync("getResources", id: "g1");
            await rig.UntilAsync(() => inspector.Count("didReceiveResources") == 3, "the last reply");
            Assert.Equal("{\"g\":\"do-plugin\"}", Resources(inspector.Last("didReceiveResources")!));
        }
    }
}
