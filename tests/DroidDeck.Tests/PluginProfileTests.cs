using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DroidDeck.Controllers;
using DroidDeck.Lib;
using DroidDeck.Models;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>switchToProfile e os perfis que vem com o plugin (manifest "Profiles").</summary>
    public class PluginProfileTests
    {
        private const string Bundled = "profiles/Deck do Plugin";
        private const string Root = "com.example.fake.sdPlugin/";
        private const string ChildId = "B2C3D4E5-0000-0000-0000-000000000002";

        private static string Action(string uuid, string extra = "\"Settings\":{}") =>
            "{\"Name\":\"x\",\"UUID\":\"" + uuid + "\",\"States\":[{\"Title\":\"t\"},{\"Title\":\"u\"}]," + extra + "}";

        private static string Hotkey => Action("com.elgato.streamdeck.system.hotkey",
            "\"Settings\":{\"Hotkeys\":[{\"KeyCtrl\":true,\"VKeyCode\":67}]}");

        private static string Open => Action("com.elgato.streamdeck.system.open", "\"Settings\":{\"path\":\"calc.exe\"}");

        // Tudo o que um arquivo hostil poderia tentar, mais o que deve ficar.
        private static byte[] ProfileFile()
        {
            var root = "{\"Name\":\"Do plugin\",\"Version\":\"1.0\",\"Actions\":{" +
                "\"0,0\":" + Action(PluginZip.Counter, "\"State\":1,\"Settings\":{\"count\":41}") + "," +
                "\"1,0\":" + Hotkey + "," +
                "\"2,0\":" + Open + "," +
                "\"3,0\":" + Action("com.elgato.streamdeck.multiactions.routine",
                    "\"Settings\":{\"Routine\":[" + Open + "," + Action(PluginZip.Counter) + "]}") + "," +
                "\"4,0\":" + Action("com.other.plugin.action", "\"Settings\":{\"a\":1}") + "," +
                "\"0,1\":" + Action("com.elgato.streamdeck.profile.openchild",
                    "\"Settings\":{\"ProfileUUID\":\"" + ChildId + "\"}") + "," +
                // Uma "pasta" que aponta para um perfil do usuario: nao e deste arquivo.
                "\"1,1\":" + Action("com.elgato.streamdeck.profile.openchild",
                    "\"Settings\":{\"ProfileUUID\":\"" + PluginRig.ProfileId + "\"}") + "," +
                "\"2,1\":" + Action("com.elgato.obsstudio.record") + "," +
                // Acao so de dial: nao e tecla.
                "\"3,1\":" + Action(PluginZip.Dial) + "}}";
            var child = "{\"Name\":\"\",\"Version\":\"1.0\",\"Actions\":{" +
                "\"0,0\":" + Action("com.elgato.streamdeck.profile.backtoparent") + "," +
                "\"1,0\":" + Hotkey + "," +
                "\"2,0\":" + Action(PluginZip.Toggle) + "}}";
            return PluginZip.Build(new Dictionary<string, byte[]>
            {
                ["A.sdProfile/manifest.json"] = Encoding.UTF8.GetBytes(root),
                [$"A.sdProfile/Profiles/{ChildId}.sdProfile/manifest.json"] = Encoding.UTF8.GetBytes(child),
            });
        }

        private static byte[] Package(byte[]? file = null, string? profiles = null)
        {
            profiles ??= "[ { \"Name\": \"" + Bundled + "\", \"DeviceType\": 0, \"AutoInstall\": true }, " +
                         "{ \"Name\": \"profiles/missing\", \"DeviceType\": 2 }, " +
                         "{ \"Name\": \"../../outside\", \"DeviceType\": 0 } ]";
            var files = PluginZip.Files(PluginZip.Manifest().Replace("\"Actions\": [",
                "\"Profiles\": " + profiles + ",\n  \"Actions\": ["));
            files[Root + Bundled + ".streamDeckProfile"] = file ?? ProfileFile();
            return PluginZip.Build(files);
        }

        private static async Task<PluginRig> RigAsync(byte[]? package = null)
        {
            var rig = new PluginRig();
            rig.Options = rig.Options with { ProfileSwitchInterval = TimeSpan.Zero };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            await rig.InstallAsync(package ?? Package());
            return rig;
        }

        private static async Task<FakePlugin> RunningAsync(PluginRig rig)
        {
            rig.Save(PluginRig.Button("b1"));
            return await rig.AppearedAsync(PluginRig.Context("b1"));
        }

        private static Task SwitchAsync(FakePlugin plugin, JsonObject? payload, string? context = null,
            string device = "droiddeck-virtual")
        {
            var command = new JsonObject
            {
                ["event"] = "switchToProfile", ["context"] = context ?? plugin.Uuid, ["device"] = device,
            };
            if (payload != null) command["payload"] = payload;
            return plugin.SendAsync(command);
        }

        private static PluginProfileSwitch[] Switches(PluginRig rig) => rig.Sent
            .Where(s => s.name == PluginManager.ProfileSwitchEvent)
            .Select(s => (PluginProfileSwitch)s.payload).ToArray();

        // Um comando com resposta: o que veio antes dele ja foi tratado.
        private static async Task SyncAsync(PluginRig rig, FakePlugin plugin)
        {
            var before = plugin.Received.Count(m => (string?)m["event"] == "didReceiveGlobalSettings");
            await plugin.CommandAsync("getGlobalSettings", plugin.Uuid);
            await rig.UntilAsync(() => plugin.Received.Count(m => (string?)m["event"] == "didReceiveGlobalSettings") > before,
                "the sync");
        }

        [Fact]
        public async Task SemInstalar_NadaTroca_NadaECriado_EATelaFicaSabendoDoPedido()
        {
            await using var rig = await RigAsync();
            var plugin = await RunningAsync(rig);
            var before = rig.Profiles.GetProfiles().Select(p => p.Id).ToArray();

            await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled });
            await SyncAsync(rig, plugin);

            Assert.Empty(Switches(rig));
            Assert.Equal(before, rig.Profiles.GetProfiles().Select(p => p.Id).ToArray());
            var info = rig.Info.Profiles!.Single(p => p.Name == Bundled);
            Assert.False(info.Installed);
            Assert.True(info.Requested);
            Assert.Contains("is not installed", rig.Logs);
        }

        [Fact]
        public async Task Instalar_SoDeixaAsAcoesDoProprioPluginEANavegacao()
        {
            await using var rig = await RigAsync();
            var user = rig.Profiles.GetProfile(PluginRig.ProfileId)!;
            user.Name = Bundled;
            rig.Profiles.SaveProfile(user);
            var existing = rig.Profiles.GetProfiles().Select(p => p.Id).ToHashSet();
            var userJson = JsonSerializer.Serialize(rig.Profiles.GetProfile(PluginRig.ProfileId));

            var first = await rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled);

            Assert.Equal(userJson, JsonSerializer.Serialize(rig.Profiles.GetProfile(PluginRig.ProfileId)));
            var created = rig.Profiles.GetProfiles().Where(p => !existing.Contains(p.Id)).ToList();
            Assert.Equal(2, created.Count);
            var main = created.Single(p => p.Id == first);
            var folder = created.Single(p => p.Id != first);
            Assert.All(created, p => { Assert.Null(p.AutoSwitchApps); Assert.False(p.IsDefault); });

            var buttons = created.SelectMany(p => p.Buttons).ToList();
            Assert.All(buttons, b =>
            {
                Assert.Null(b.LongPressAction);
                Assert.Null(b.DoubleTapAction);
                Assert.Null(b.ActiveAction);
                Assert.Null(b.DynamicType);
                Assert.False(b.Toggle);
            });
            // Toda acao privilegiada que sobrou e do proprio plugin.
            var privileged = buttons.Where(b => ActionPolicy.IsPrivileged(b.Action)).Select(b => b.Action!).ToList();
            Assert.Equal(2, privileged.Count);
            Assert.All(privileged, a =>
            {
                Assert.Equal("plugin", a.Type);
                Assert.Equal(PluginZip.Id, a.Parameters["plugin"]);
                Assert.Equal(2, a.Parameters.Count);
            });
            Assert.Equal(new[] { "back", "open_profile", "plugin", "plugin" },
                buttons.Where(b => b.Action != null).Select(b => b.Action!.Type).OrderBy(t => t).ToArray());
            Assert.Equal(folder.Id, buttons.Single(b => b.Action?.Type == "open_profile").Action!.Parameters["profileId"]);
            Assert.DoesNotContain("calc.exe", JsonSerializer.Serialize(created));
            Assert.DoesNotContain("\"count\"", JsonSerializer.Serialize(created));

            // As configuracoes do arquivo vao para a instancia, e o plugin ja as recebe.
            var counter = main.Buttons.Single(b => b.Row == 0 && b.Column == 0);
            var context = PluginRig.Context(counter.Id);
            var plugin = await rig.AppearedAsync(context);
            var appear = plugin.Received.First(m => (string?)m["event"] == "willAppear" && (string?)m["context"] == context);
            Assert.Equal(41, (int)appear["payload"]!["settings"]!["count"]!);
            Assert.Equal(1, (int)appear["payload"]!["state"]!);
            Assert.Contains(rig.Sent, s => s.name == "ReceiveDeckUpdate");

            // De novo: nada duplica.
            Assert.Equal(first, await rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled));
            Assert.Equal(existing.Count + 2, rig.Profiles.GetProfiles().Count);
        }

        [Fact]
        public async Task Trocar_SoParaOsPerfisInstaladosDoProprioPlugin()
        {
            await using var rig = await RigAsync();
            var first = await rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled);
            var plugin = await RunningAsync(rig);

            await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled });
            await rig.UntilAsync(() => Switches(rig).Length == 1, "the switch");
            Assert.Equal(new PluginProfileSwitch(PluginZip.Id, first), Switches(rig)[0]);

            // Sem perfil: voltar ao anterior (quem sabe qual e e o proprio deck).
            await SwitchAsync(plugin, new JsonObject());
            await SwitchAsync(plugin, null);
            await rig.UntilAsync(() => Switches(rig).Length == 3, "the way back");
            Assert.Null(Switches(rig)[1].ProfileId);

            // Perfis do usuario (por nome ou id), a pasta instalada, outro nome, pagina que nao
            // existe, contexto, aparelho e tipos errados: nada.
            var user = rig.Profiles.GetProfile(PluginRig.ProfileId)!;
            foreach (var name in new[] { user.Name, user.Id, "Default", first!, "Do plugin", Bundled.ToUpperInvariant(),
                         "profiles/missing" })
                await SwitchAsync(plugin, new JsonObject { ["profile"] = name });
            foreach (var page in new JsonNode[] { 1, -1, 99, "0" })
                await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled, ["page"] = page });
            await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled }, context: PluginRig.Context("b1"));
            await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled }, device: "outro");
            await SwitchAsync(plugin, new JsonObject { ["profile"] = 5 });
            await SyncAsync(rig, plugin);
            Assert.Equal(3, Switches(rig).Length);

            // O plugin nao recebe nada sobre perfis.
            var received = string.Concat(plugin.Received.Select(m => m.ToJsonString()));
            Assert.DoesNotContain(first!, received);

            // Apagado pelo usuario: nao troca mais; instalar de novo cria outro.
            rig.Profiles.DeleteProfile(first!);
            await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled });
            await SyncAsync(rig, plugin);
            Assert.Equal(3, Switches(rig).Length);
            var again = await rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled);
            Assert.NotEqual(first, again);
            await SwitchAsync(plugin, new JsonObject { ["profile"] = Bundled, ["page"] = 0 });
            await rig.UntilAsync(() => Switches(rig).Length == 4, "the new one");
            Assert.Equal(again, Switches(rig)[3].ProfileId);
        }

        [Fact]
        public async Task TrocasSeguidas_TemUmIntervalo()
        {
            await using var rig = await PluginRig.StartedAsync(install: false);
            await rig.InstallAsync(Package());
            var plugin = await RunningAsync(rig);

            for (var i = 0; i < 20; i++) await SwitchAsync(plugin, new JsonObject());
            await SyncAsync(rig, plugin);

            Assert.Single(Switches(rig));
        }

        [Fact]
        public async Task OInstaladoValeDepoisDeReiniciar()
        {
            await using var rig = await RigAsync();
            var first = await rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled);
            await rig.StopAsync();
            await rig.StartAsync();

            Assert.True(rig.Info.Profiles!.Single(p => p.Name == Bundled).Installed);
            Assert.Equal(first, await rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled));
        }

        [Theory]
        [InlineData("profiles/missing")]
        [InlineData("../../outside")]
        [InlineData("Test")]
        [InlineData("")]
        public async Task Instalar_NomeSemArquivoNaPastaOuForaDoManifest_Recusa(string name)
        {
            await using var rig = await RigAsync();
            // Um arquivo valido fora da pasta do plugin, onde "../../outside" apontaria.
            File.WriteAllBytes(Path.Combine(rig.Root, "outside.streamDeckProfile"), ProfileFile());
            var count = rig.Profiles.GetProfiles().Count;

            await Assert.ThrowsAsync<LocalizedException>(() => rig.Manager.InstallProfileAsync(PluginZip.Id, name));

            Assert.Equal(count, rig.Profiles.GetProfiles().Count);
        }

        public static IEnumerable<object[]> Broken()
        {
            yield return new object[] { new byte[] { 1, 2, 3 } };
            yield return new object[] { PluginZip.Build(new() { ["a.txt"] = new byte[] { 1 } }) };
            yield return new object[]
            {
                PluginZip.Build(new() { ["A.sdProfile/manifest.json"] = "{\"Name\":5,\"Actions\":{}}"u8.ToArray() }),
            };
            yield return new object[]
            {
                PluginZip.Build(new()
                {
                    ["A.sdProfile/manifest.json"] =
                        "{\"Actions\":{\"0,0\":{\"UUID\":\"com.example.fake.counter\",\"Settings\":{\"a\":1,\"a\":2}}}}"u8.ToArray(),
                }),
            };
        }

        [Theory]
        [MemberData(nameof(Broken))]
        public async Task Instalar_ArquivoEstragado_RecusaSemCriarNada(byte[] file)
        {
            await using var rig = await RigAsync(Package(file));
            var count = rig.Profiles.GetProfiles().Count;

            await Assert.ThrowsAsync<LocalizedException>(() => rig.Manager.InstallProfileAsync(PluginZip.Id, Bundled));

            Assert.Equal(count, rig.Profiles.GetProfiles().Count);
        }

        [Fact]
        public void Sanitize_TiraTudoOQueNaoForDoPluginOuNavegacao()
        {
            using var plugin = new TempPlugin();
            var manifest = PluginManifest.Load(plugin.Folder);
            DeckAction Make(string type, params (string, string)[] p) =>
                new() { Type = type, Parameters = p.ToDictionary(x => x.Item1, x => x.Item2) };
            var own = Make("plugin", ("plugin", manifest.Uuid), ("action", TempPlugin.ActionUuid));
            var bad = new[]
            {
                Make("hotkey", ("keys", "^c")), Make("launch_app", ("path", "calc")), Make("LAUNCHAPP"), Make("script"),
                Make("http"), Make("network"), Make("key"), Make("multi", ("steps", "[]")),
                Make("open_profile", ("profileId", "do-usuario")), Make("back", ("x", "y")),
                Make("plugin", ("plugin", "outro"), ("action", TempPlugin.ActionUuid)),
                Make("plugin", ("plugin", manifest.Uuid), ("action", "inexistente")),
                Make("Plugin", ("plugin", manifest.Uuid), ("action", TempPlugin.ActionUuid)),
            };
            var profile = new DeckProfile
            {
                Id = "p", IsDefault = true, AutoSwitchApps = new() { "explorer" },
                Buttons = bad.Select(a => new DeckButton
                {
                    Action = a, LongPressAction = a, DoubleTapAction = a, ActiveAction = a, Toggle = true,
                    DynamicType = "command", DynamicParameters = new() { ["command"] = "calc" },
                }).Append(new DeckButton { Action = own }).ToList(),
            };

            PluginBundledProfiles.Sanitize(new[] { profile }, manifest, manifest.Uuid);

            Assert.Null(profile.AutoSwitchApps);
            Assert.False(profile.IsDefault);
            Assert.Same(own, profile.Buttons[^1].Action);
            Assert.All(profile.Buttons.SkipLast(1), b =>
            {
                Assert.Null(b.Action);
                Assert.All(DeckButton.ActionSlots, slot => Assert.Null(b.ActionFor(slot)));
                Assert.False(ActionPolicy.IsPrivilegedInfo(b));
                Assert.False(b.Toggle);
            });
        }

        [Theory]
        [InlineData("192.168.0.9", null)]
        [InlineData("127.0.0.1", "X-Forwarded-For")]
        [InlineData("127.0.0.1", "Forwarded")]
        public async Task Instalar_SoPeloPc(string ip, string? header)
        {
            await using var rig = await RigAsync();
            var http = new DefaultHttpContext();
            http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            if (header != null) http.Request.Headers[header] = "for=192.168.0.9";
            var controller = new PluginsController(rig.Manager) { ControllerContext = new ControllerContext { HttpContext = http } };

            var result = await controller.InstallProfile(PluginZip.Id, new PluginsController.ProfileRequest { Name = Bundled });

            Assert.Equal(403, Assert.IsType<ObjectResult>(result).StatusCode);
            Assert.False(rig.Info.Profiles!.Single(p => p.Name == Bundled).Installed);
        }
    }
}
