using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DroidDeck.Actions;
using DroidDeck.Actions.Providers;
using DroidDeck.Lib;
using DroidDeck.Models;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DroidDeck.Tests
{
    public class PluginManagerTests
    {
        [Fact]
        public async Task Desligado_PorPadrao_NadaSobeMesmoComPluginEBotao()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            await rig.AppearedAsync(PluginRig.Context("b1"));
            await rig.Manager.SetEnabledAsync(false);
            await rig.StopAsync();
            var launched = rig.Launcher.Launched.Count;
            var nodeCalls = rig.Node.Calls;

            // O DroidDeck de novo, com o recurso desligado.
            await rig.StartAsync();
            rig.Press("b1");
            rig.Save(PluginRig.Button("b1"), PluginRig.Button("b2", column: 1));
            await Task.Delay(300);

            Assert.False(rig.Manager.Enabled);
            Assert.Equal(launched, rig.Launcher.Launched.Count);
            var overview = rig.Manager.Overview();
            Assert.False(overview.Enabled);
            Assert.Null(overview.Node);
            Assert.Equal(nodeCalls, rig.Node.Calls);
            Assert.Equal("disabled", Assert.Single(overview.Plugins).Status);
            Assert.Empty(rig.Manager.GetState().Buttons);
            await Assert.ThrowsAsync<LocalizedException>(() => rig.InstallAsync());
        }

        [Fact]
        public async Task InstalacaoNova_ComecaDesligada()
        {
            await using var rig = await PluginRig.StartedAsync(enable: false, install: false);

            Assert.False(rig.Manager.Enabled);
            Assert.False(Directory.Exists(Path.Combine(rig.Root, "Plugins")));
            await Task.Delay(100);
            Assert.Empty(rig.Launcher.Launched);
        }

        [Fact]
        public async Task SemBotao_NaoSobe_EParaQuandoOUltimoBotaoSome()
        {
            await using var rig = await PluginRig.StartedAsync();
            await Task.Delay(200);
            Assert.Empty(rig.Launcher.Launched);
            Assert.Equal("stopped", rig.Info.Status);

            rig.Save(PluginRig.Button("b1"));
            var plugin = await rig.AppearedAsync(PluginRig.Context("b1"));
            await rig.UntilAsync(() => rig.Info.Status == "running", "running");
            Assert.Equal(1, rig.Info.Buttons);

            rig.Save();
            await rig.UntilAsync(() => plugin.Disposed, "the idle stop");
            Assert.Contains("willDisappear:" + PluginRig.Context("b1"), plugin.Events("willDisappear"));
            Assert.Equal("stopped", rig.Info.Status);
            Assert.Single(rig.Launcher.Launched);
        }

        [Fact]
        public async Task CicloDeUmBotao_CriarEditarMoverEApagar()
        {
            await using var rig = await PluginRig.StartedAsync();
            var context = PluginRig.Context("b1");
            // Outra tecla segura o processo de pe durante o teste.
            var anchor = PluginRig.Button("anchor", row: 2);

            rig.Save(anchor, PluginRig.Button("b1", row: 1, column: 2));
            var plugin = await rig.AppearedAsync(context);
            var appear = plugin.Last("willAppear", context);
            Assert.Equal(PluginZip.Counter, (string?)appear["action"]);
            Assert.Equal(2, (int)appear["payload"]!["coordinates"]!["column"]!);
            Assert.Equal(1, (int)appear["payload"]!["coordinates"]!["row"]!);
            var title = plugin.Last("titleParametersDidChange", context)["payload"]!;
            Assert.Equal("zero", (string?)title["title"]);
            Assert.Equal("top", (string?)title["titleParameters"]!["titleAlignment"]);
            Assert.Equal(14, (int)title["titleParameters"]!["fontSize"]!);

            // Mudar so o rotulo nao tira a tecla.
            rig.Save(anchor, PluginRig.Button("b1", row: 1, column: 2, label: "Meu"));
            await rig.UntilAsync(() => (string?)plugin.Last("titleParametersDidChange", context)["payload"]!["title"] == "Meu", "the new title");
            Assert.Single(plugin.Events("willAppear"), e => e.EndsWith(context));
            Assert.DoesNotContain("willDisappear:" + context, plugin.Events("willDisappear"));

            // Mover: sai e entra, com o mesmo contexto.
            rig.Save(anchor, PluginRig.Button("b1", row: 0, column: 4, label: "Meu"));
            await rig.UntilAsync(() => plugin.Events("willAppear").Count(e => e.EndsWith(context)) == 2, "the move");
            Assert.Equal(new[] { "willAppear:" + context, "willDisappear:" + context, "willAppear:" + context },
                plugin.Events("willAppear", "willDisappear").Where(e => e.EndsWith(context)).ToArray());
            Assert.Equal(4, (int)plugin.Last("willAppear", context)["payload"]!["coordinates"]!["column"]!);

            rig.Save(anchor);
            await rig.UntilAsync(() => plugin.Events("willDisappear").Contains("willDisappear:" + context), "the delete");
            await rig.UntilAsync(() => rig.Look("b1") == null, "the look to go away");
            Assert.Contains(rig.Sent, s => s.payload is PluginLookDelta { ButtonId: "b1", Look: null });
        }

        [Fact]
        public async Task Toque_MandaKeyDownEKeyUp_UmaInstanciaPorGesto()
        {
            await using var rig = await PluginRig.StartedAsync();
            var button = PluginRig.Button("b1");
            button.LongPressAction = PluginRig.Action(PluginZip.Counter);
            // A acao do estado ligado so vale com Toggle.
            button.ActiveAction = PluginRig.Action(PluginZip.Counter);
            rig.Save(button);
            var tap = PluginRig.Context("b1");
            var held = PluginRig.Context("b1", slot: "longPress");
            var plugin = await rig.AppearedAsync(held);
            Assert.NotEqual(tap, held);
            Assert.Equal(2, plugin.Events("willAppear").Count);

            rig.Press("b1");
            rig.Press("b1", "longPress");

            await rig.UntilAsync(() => plugin.Events("keyDown", "keyUp").Count == 4, "the keys");
            Assert.Equal(new[] { "keyDown:" + tap, "keyUp:" + tap, "keyDown:" + held, "keyUp:" + held },
                plugin.Events("keyDown", "keyUp").ToArray());
        }

        [Fact]
        public async Task Toque_PeloExecutor_RodaSoDeBotaoSalvo_NuncaAvulso()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var plugin = await rig.AppearedAsync(PluginRig.Context("b1"));
            var executor = new ActionExecutorService(NullLogger<ActionExecutorService>.Instance, new IActionProvider[]
            {
                new PluginActionProvider(rig.Manager),
                new MultiProvider(NullLogger<MultiProvider>.Instance, new Conditions(new ServiceCollection().BuildServiceProvider())),
            });
            var saved = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons;

            await executor.ExecuteActionAsync(PluginRig.Action(PluginZip.Counter));
            await executor.ExecuteActionAsync(PluginRig.Action(PluginZip.Toggle), "b1");
            // Uma multi-acao que nao esta salva no botao nao roda o plugin, mesmo com o id dele.
            var loose = new DeckAction
            {
                Type = "multi",
                Parameters = new() { ["steps"] = "[{\"type\":\"plugin\",\"parameters\":{\"plugin\":\"com.example.fake\",\"action\":\"com.example.fake.counter\"}}]" },
            };
            await executor.ExecuteActionAsync(loose, "b1");
            await executor.ExecuteActionAsync(loose);
            await Task.Delay(300);
            Assert.Empty(plugin.Events("keyDown"));

            await executor.ExecuteActionAsync(saved[0].Action!, "b1");
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "the press");
        }

        [Fact]
        public async Task Configuracoes_FicamCifradasForaDoPerfil_ESobrevivemAoReinicio()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);

            await plugin.CommandAsync("setSettings", context, new JsonObject { ["token"] = "segredo-da-instancia" });
            await plugin.CommandAsync("setGlobalSettings", plugin.Uuid, new JsonObject { ["apiKey"] = "segredo-global" });
            await plugin.CommandAsync("setState", context, new JsonObject { ["state"] = 1 });
            await rig.UntilAsync(() => rig.Look("b1") is { State: 1 }, "the state");
            await rig.StopAsync();

            var data = File.ReadAllText(rig.DataFile);
            Assert.StartsWith("DDSECRET1\n", data);
            Assert.DoesNotContain("segredo", data);
            foreach (var file in Directory.GetFiles(Path.Combine(rig.Root, "Roaming"), "*", SearchOption.AllDirectories))
                Assert.DoesNotContain("segredo", File.ReadAllText(file));
            var profile = rig.Profiles.GetProfile(PluginRig.ProfileId)!;
            Assert.DoesNotContain("segredo", JsonSerializer.Serialize(profile));
            Assert.Equal(new[] { "action", "plugin" }, profile.Buttons[0].Action!.Parameters.Keys.OrderBy(k => k));
            var shared = ProfileShare.Decode(ProfileShare.Encode(profile));
            Assert.DoesNotContain("segredo", JsonSerializer.Serialize(shared));
            var backup = new BackupService(rig.Profiles, new ThemeService(NullLogger<ThemeService>.Instance)).Export();
            using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(backup)))
                foreach (var entry in zip.Entries)
                    Assert.DoesNotContain("segredo", new StreamReader(entry.Open()).ReadToEnd());

            await rig.StartAsync();
            await rig.UntilAsync(() => rig.Launcher.Launched.Count == 2, "the second process");
            var again = await rig.AppearedAsync(context);
            var appear = again.Last("willAppear", context)["payload"]!;
            Assert.Equal("segredo-da-instancia", (string?)appear["settings"]!["token"]);
            Assert.Equal(1, (int)appear["state"]!);
            await again.SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = again.Uuid, ["id"] = "g" });
            await rig.UntilAsync(() => again.Received.Any(m => (string?)m["event"] == "didReceiveGlobalSettings"), "globals");
            Assert.Equal("segredo-global", (string?)again.Last("didReceiveGlobalSettings")["payload"]!["settings"]!["apiKey"]);
        }

        [Theory]
        [InlineData("delete")]
        [InlineData("disable-plugin")]
        [InlineData("disable-feature")]
        [InlineData("shutdown")]
        public async Task SetSettingsNaDespedida_NaoSePerde(string how)
        {
            // Janela folgada: o que se testa e que a mensagem atrasada e guardada, nao a rapidez
            // da maquina. Numa de poucos nucleos, os 150 ms dos outros testes as vezes nao bastam.
            await using var rig = new PluginRig();
            rig.Options = rig.Options with { DrainQuiet = TimeSpan.FromSeconds(1) };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            await rig.InstallAsync();
            var context = PluginRig.Context("b1");
            rig.Launcher.OnMessage = async (p, m) =>
            {
                if ((string?)m["event"] != "willDisappear") return;
                // Como um plugin que salva o que tinha em memoria ao sair, um pouco depois.
                await Task.Delay(40);
                await p.CommandAsync("setSettings", (string?)m["context"], new JsonObject { ["saved"] = "at the end" });
            };
            rig.Save(PluginRig.Button("anchor", row: 2), PluginRig.Button("b1"));
            await rig.AppearedAsync(context);

            switch (how)
            {
                case "delete":
                    rig.Save(PluginRig.Button("anchor", row: 2));
                    await rig.UntilAsync(() => (string?)rig.Manager.Store(PluginZip.Id).Get(context)?.Settings["saved"] == "at the end",
                        "the late settings");
                    break;
                case "disable-plugin":
                    await rig.Manager.SetPluginEnabledAsync(PluginZip.Id, false);
                    break;
                case "disable-feature":
                    await rig.Manager.SetEnabledAsync(false);
                    break;
                case "shutdown":
                    await rig.StopAsync();
                    break;
            }

            Assert.Equal("at the end", (string?)rig.Manager.Store(PluginZip.Id).Get(context)!.Settings["saved"]);
            if (how != "delete") Assert.Equal(0, rig.Launcher.Running);
        }

        [Fact]
        public async Task CopiarBotao_ACopiaTemContextoProprioComAsMesmasConfiguracoes()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var original = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(original);
            await plugin.CommandAsync("setSettings", original, new JsonObject { ["count"] = 7 });
            await rig.UntilAsync(() => rig.Manager.Store(PluginZip.Id).Get(original)!.Settings.Count == 1, "settings");

            Assert.Equal(StreamDeckConfigService.CopyButtonResult.Ok, rig.Profiles.CopyButton(
                PluginRig.ProfileId, "b1", PluginRig.ProfileId, 0, 1, move: false));
            var copyId = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.Single(b => b.Id != "b1").Id;
            var copy = PluginRig.Context(copyId);
            await rig.AppearedAsync(copy);

            Assert.NotEqual(original, copy);
            Assert.Equal(7, (int)plugin.Last("willAppear", copy)["payload"]!["settings"]!["count"]!);
            await plugin.CommandAsync("setSettings", copy, new JsonObject { ["count"] = 100 });
            await rig.UntilAsync(() => (int)rig.Manager.Store(PluginZip.Id).Get(copy)!.Settings["count"]! == 100, "the copy");
            Assert.Equal(7, (int)rig.Manager.Store(PluginZip.Id).Get(original)!.Settings["count"]!);

            // Mover entre perfis mantem o id, logo a instancia.
            rig.Profiles.SaveProfile(new DeckProfile { Id = "p2", Name = "Other" });
            rig.Profiles.CopyButton(PluginRig.ProfileId, "b1", "p2", 2, 3, move: true);
            await rig.UntilAsync(() => plugin.Events("willAppear").Count(e => e.EndsWith(original)) == 2, "the move");
            Assert.Equal(7, (int)plugin.Last("willAppear", original)["payload"]!["settings"]!["count"]!);
            Assert.Equal(3, (int)plugin.Last("willAppear", original)["payload"]!["coordinates"]!["column"]!);
        }

        [Fact]
        public async Task ApagarPerfilERestaurar_RecuperaAsConfiguracoes_AteVencerOPrazo()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            await plugin.CommandAsync("setSettings", context, new JsonObject { ["count"] = 5 });
            await rig.UntilAsync(() => rig.Manager.Store(PluginZip.Id).Get(context)!.Settings.Count == 1, "settings");
            var backup = new BackupService(rig.Profiles, new ThemeService(NullLogger<ThemeService>.Instance));
            var file = backup.Export();

            rig.Profiles.DeleteProfile(PluginRig.ProfileId);
            await rig.UntilAsync(() => plugin.Events("willDisappear").Contains("willDisappear:" + context), "disappear");
            await rig.UntilAsync(() => rig.Manager.Store(PluginZip.Id).Get(context)?.OrphanedAt != null, "orphaned");

            backup.Import(BackupService.Read(new MemoryStream(file)));
            await rig.UntilAsync(() => rig.Launcher.Current.Events("willAppear").Count(e => e.EndsWith(context)) >= 1
                                       && rig.Manager.Store(PluginZip.Id).Get(context)!.OrphanedAt == null, "restore");
            await rig.UntilAsync(() => rig.Launcher.Current.Events("willAppear").LastOrDefault()?.EndsWith(context) == true, "appear");
            Assert.Equal(5, (int)rig.Launcher.Current.Last("willAppear", context)["payload"]!["settings"]!["count"]!);

            var store = rig.Manager.Store(PluginZip.Id);
            store.Retain(new HashSet<string>(), DateTime.UtcNow, TimeSpan.FromDays(30));
            store.Retain(new HashSet<string>(), DateTime.UtcNow.AddDays(31), TimeSpan.FromDays(30));
            Assert.Null(store.Get(context));
        }

        [Fact]
        public async Task Queda_ReiniciaComLimite_EReiniciarDeNovoZera()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var first = await rig.AppearedAsync(context);

            first.Crash(3);
            await rig.UntilAsync(() => rig.Launcher.Launched.Count == 2, "the restart");
            await rig.AppearedAsync(context);
            Assert.True(first.Disposed);
            Assert.Contains("exit code 3", rig.Logs);

            // Daqui em diante ele nao sobe mais: 3 tentativas e desiste. O motivo esta no log dele.
            var logs = Directory.CreateDirectory(Path.Combine(rig.Root, "Plugins", "com.example.fake.sdPlugin", "logs"));
            File.WriteAllText(Path.Combine(logs.FullName, "com.example.fake.0.log"), "ERR_NOT_SUPPORTED: no\n");
            rig.Launcher.ExitImmediately = _ => 0;
            rig.Launcher.Current.Crash();
            await rig.UntilAsync(() => rig.Info.Status == "failed", "giving up");
            var attempts = rig.Launcher.Launched.Count;
            await Task.Delay(300);
            Assert.Equal(attempts, rig.Launcher.Launched.Count);
            Assert.Equal(4, attempts);
            Assert.NotNull(rig.Info.Error);
            Assert.Contains("ERR_NOT_SUPPORTED", rig.Logs);
            Assert.Contains("boom on startup", rig.Logs);
            Assert.Contains("ERR_NOT_SUPPORTED: no", string.Join("\n", rig.Manager.Logs(PluginZip.Id)!.Value.pluginLog));
            await rig.UntilAsync(() => rig.Look("b1")?.Status == "failed", "the failed look");

            // Tocar num botao de um plugin que desistiu: alerta na tecla, sem travar.
            rig.Press("b1");
            await rig.UntilAsync(() => rig.Sent.Any(s => s.payload is PluginFeedbackMessage { ButtonId: "b1", Kind: "alert" }), "alert");

            rig.Launcher.ExitImmediately = null;
            Assert.True(rig.Manager.Restart(PluginZip.Id));
            await rig.UntilAsync(() => rig.Info.Status == "running", "running again");
            Assert.Null(rig.Info.Error);
        }

        [Theory]
        [InlineData(null, "Node.js")]
        [InlineData("18.2.0", "18.2.0")]
        [InlineData("20.0.0", "24")]
        public async Task SemNodeOuNodeAntigo_FalhaComMensagem_SemTentarExecutar(string? installed, string expected)
        {
            await using var rig = await PluginRig.StartedAsync(install: false);
            rig.Node.Node = installed == null ? null
                : new NodeInstall("node-fake.exe", installed, SystemNodeLocator.Major(installed)!.Value);
            await rig.InstallAsync(PluginZip.Build(PluginZip.Files(PluginZip.Manifest(node: "24"))));
            rig.Save(PluginRig.Button("b1"));

            await rig.UntilAsync(() => rig.Info.Status == "failed", "failed");

            Assert.Contains(expected, rig.Info.Error);
            Assert.Empty(rig.Launcher.Launched);
        }

        [Fact]
        public async Task DesligarEDesinstalar_ParamOProcessoEApagamOsDados()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            await plugin.CommandAsync("setSettings", context, new JsonObject { ["count"] = 1 });
            await rig.UntilAsync(() => File.Exists(rig.DataFile), "the data file");

            Assert.True(await rig.Manager.SetPluginEnabledAsync(PluginZip.Id, false));
            Assert.True(plugin.Disposed);
            Assert.Equal("disabled", rig.Info.Status);
            await rig.UntilAsync(() => rig.Look("b1")?.Status == "unavailable", "unavailable");
            rig.Press("b1");
            await Task.Delay(100);
            Assert.Single(rig.Launcher.Launched);

            // Continua desligado depois de reiniciar o DroidDeck.
            await rig.StopAsync();
            await rig.StartAsync();
            await Task.Delay(200);
            Assert.Single(rig.Launcher.Launched);

            Assert.True(await rig.Manager.SetPluginEnabledAsync(PluginZip.Id, true));
            var again = await rig.AppearedAsync(context);

            Assert.True(await rig.Manager.UninstallAsync(PluginZip.Id));
            Assert.True(again.Disposed);
            Assert.Empty(rig.Manager.List());
            Assert.False(Directory.Exists(Path.Combine(rig.Root, "Plugins", "com.example.fake.sdPlugin")));
            Assert.False(File.Exists(rig.DataFile));
            await rig.UntilAsync(() => rig.Look("b1") is { Status: "unavailable", Image: null }, "the orphan button");
            await Task.Delay(100);
            Assert.False(File.Exists(rig.DataFile));
            Assert.False(await rig.Manager.UninstallAsync(PluginZip.Id));
            Assert.False(await rig.Manager.UninstallAsync("..\\.."));
        }

        [Fact]
        public async Task Atualizar_MantemConfiguracoes_ETrocaOsArquivos()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            await plugin.CommandAsync("setSettings", context, new JsonObject { ["count"] = 9 });
            await rig.UntilAsync(() => rig.Manager.Store(PluginZip.Id).Get(context)!.Settings.Count == 1, "settings");

            var files = PluginZip.Files(PluginZip.Manifest(version: "2.0.0.0"));
            files["com.example.fake.sdPlugin/new.txt"] = new byte[] { 1 };
            var info = await rig.InstallAsync(PluginZip.Build(files));

            Assert.Equal("2.0.0.0", info.Version);
            // O historico vem junto, sem ganhar outra hora na frente.
            var log = rig.Manager.Logs(PluginZip.Id)!.Value.lines;
            Assert.Contains(log, l => l.EndsWith("installed version 1.0.0.0"));
            Assert.All(log, l => Assert.DoesNotMatch(@"^\d\d:\d\d:\d\d \d\d:\d\d:\d\d ", l));
            Assert.True(plugin.Disposed);
            await rig.UntilAsync(() => rig.Launcher.Launched.Count == 2, "the new process");
            var updated = await rig.AppearedAsync(context);
            Assert.Equal(9, (int)updated.Last("willAppear", context)["payload"]!["settings"]!["count"]!);
            Assert.True(File.Exists(Path.Combine(rig.Root, "Plugins", "com.example.fake.sdPlugin", "new.txt")));
            Assert.Single(Directory.GetDirectories(Path.Combine(rig.Root, "Plugins")));

            // Um pacote recusado nao mexe no que esta instalado.
            await Assert.ThrowsAnyAsync<LocalizedException>(() => rig.InstallAsync(PluginZip.Build(
                PluginZip.Files(PluginZip.Manifest(codePath: "bin/missing.js")))));
            Assert.Equal("2.0.0.0", rig.Info.Version);
            Assert.Single(Directory.GetDirectories(Path.Combine(rig.Root, "Plugins")));
        }

        [Fact]
        public async Task Visual_ComecaNoPadraoDoManifest_SegueOPlugin_ENaoVaiParaOPerfil()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);

            await rig.UntilAsync(() => rig.Look("b1")?.Status == "running", "the first look");
            var look = rig.Look("b1")!;
            Assert.Equal("zero", look.Title);
            Assert.Equal("top", look.TitleAlignment);
            Assert.Equal("#00ff00", look.TitleColor);
            Assert.Equal(14, look.FontSize);
            // imgs/even@2x.png (288 px) chega reduzida para 144.
            var png = Convert.FromBase64String(look.Image!["data:image/png;base64,".Length..]);
            Assert.Equal(("png", 144, 144), IconPackImages.ReadRaster(png));

            await plugin.CommandAsync("setTitle", context, new JsonObject { ["title"] = "agora" });
            await plugin.CommandAsync("setImage", context, new JsonObject { ["image"] = "data:image/svg+xml,<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"5\" height=\"5\"/></svg>" });
            await rig.UntilAsync(() => rig.Look("b1") is { Title: "agora" } l && l.Image!.StartsWith("data:image/svg+xml;base64,"), "the plugin look");

            // Uma imagem recusada volta para a do manifest.
            await plugin.CommandAsync("setImage", context, new JsonObject { ["image"] = "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>x()</script></svg>" });
            await rig.UntilAsync(() => rig.Look("b1")!.Image!.StartsWith("data:image/png"), "the fallback");

            await plugin.CommandAsync("setTitle", context, new JsonObject());
            await plugin.CommandAsync("setState", context, new JsonObject { ["state"] = 1 });
            await rig.UntilAsync(() => rig.Look("b1") is { State: 1, Title: null, ShowTitle: false } l && l.Image!.StartsWith("data:image/svg"), "state 1");

            var saved = JsonSerializer.Serialize(rig.Profiles.GetProfile(PluginRig.ProfileId));
            Assert.DoesNotContain("data:image", saved);
            Assert.DoesNotContain("agora", saved);
            var state = Assert.IsType<PluginDeckState>(new PluginActionProvider(rig.Manager).GetState());
            Assert.True(state.Enabled);
            Assert.Equal(1, state.Buttons["b1"]["tap"].State);
        }

        [Fact]
        public async Task Visual_UmPluginAnimandoNaoInundaOsClientes()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            await rig.UntilAsync(() => rig.Look("b1")?.Status == "running", "running");
            await Task.Delay(100);
            rig.Sent.Clear();

            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 600; i++)
            {
                await plugin.CommandAsync("setTitle", context, new JsonObject { ["title"] = i.ToString() });
                await plugin.CommandAsync("showOk", context);
            }
            await rig.UntilAsync(() => rig.Look("b1")?.Title == "599", "the last frame");
            await Task.Delay(100);

            var intervals = clock.Elapsed.TotalMilliseconds / rig.Options.LookInterval.TotalMilliseconds;
            Assert.InRange(rig.Sent.Count(s => s.name == "ReceivePluginLook"), 1, (int)intervals + 2);
            Assert.InRange(rig.Sent.Count(s => s.name == "ReceivePluginFeedback"), 1,
                (int)(clock.Elapsed / rig.Options.FeedbackInterval) + 2);
        }

        [Fact]
        public async Task AcaoQueOPluginNaoTemOuDeDial_FicaIndisponivel()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("dial", PluginZip.Dial), PluginRig.Button("gone", "com.example.fake.gone", column: 1),
                new DeckButton { Id = "other", Column = 2, Action = PluginRig.Action("x", "com.not.installed") });

            await rig.UntilAsync(() => rig.Look("dial")?.Status == "unavailable" && rig.Look("gone")?.Status == "unavailable"
                                       && rig.Look("other")?.Status == "unavailable", "unavailable looks");
            rig.Press("dial");
            rig.Press("other");
            await Task.Delay(200);

            Assert.Empty(rig.Launcher.Launched);
            var dial = rig.Info.Actions.Single(a => a.Id == PluginZip.Dial);
            Assert.False(dial.Supported);
            Assert.True(dial.HasPropertyInspector);
            Assert.True(rig.Info.Actions.Single(a => a.Id == PluginZip.Toggle).Supported);
            Assert.StartsWith("data:image/png;base64,", rig.Info.Actions.Single(a => a.Id == PluginZip.Counter).Icon);
        }

        [Fact]
        public async Task OpenUrl_SoHttp_AbertoNoPc_ComLimite()
        {
            await using var rig = await PluginRig.StartedAsync();
            rig.Save(PluginRig.Button("b1"));
            var plugin = await rig.AppearedAsync(PluginRig.Context("b1"));

            foreach (var url in new[] { "file:///c:/windows/system32/calc.exe", "steam://run/1", "calc.exe", "javascript:alert(1)",
                         "https://example.invalid/a", "https://example.invalid/b", "http://example.invalid/c" })
                await plugin.CommandAsync("openUrl", null, new JsonObject { ["url"] = url });
            await rig.UntilAsync(() => rig.Logs.Contains("too many"), "the rate limit");

            Assert.Equal("https://example.invalid/a", Assert.Single(rig.Opener.Opened).AbsoluteUri);
            Assert.Contains("only http and https", rig.Logs);
        }

        [Fact]
        public async Task PluginHostil_NaoTravaOToqueNemOServidor()
        {
            await using var rig = await PluginRig.StartedAsync();
            // Registra e depois nao le mais nada.
            rig.Launcher.OnMessage = (_, _) => Task.Delay(TimeSpan.FromMinutes(1));
            rig.Save(PluginRig.Button("b1"));
            await rig.UntilAsync(() => rig.Launcher.Launched.Count == 1, "launch");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 100; i++) rig.Press("b1");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));

            await rig.Manager.SetEnabledAsync(false).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(rig.Launcher.Current.Disposed);
        }

        [Fact]
        public async Task ListaERemoveSemRecursoLigado()
        {
            await using var rig = await PluginRig.StartedAsync();
            await rig.Manager.SetEnabledAsync(false);

            Assert.Equal("disabled", rig.Info.Status);
            Assert.True(await rig.Manager.UninstallAsync(PluginZip.Id));
            Assert.Empty(rig.Manager.List());
            Assert.Empty(rig.Launcher.Launched);
        }

        [Fact]
        public async Task DadosIlegiveis_SaoGuardadosDeLado_SemDerrubar()
        {
            await using var rig = await PluginRig.StartedAsync();
            await rig.StopAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(rig.DataFile)!);
            File.WriteAllText(rig.DataFile, "DDSECRET1\nQUJD");

            await rig.StartAsync();
            rig.Save(PluginRig.Button("b1"));
            await rig.AppearedAsync(PluginRig.Context("b1"));

            Assert.True(File.Exists(rig.DataFile + ".bad"));
        }
    }

    public class PluginPolicyTests
    {
        private static DeckProfile Profile(params DeckButton[] buttons) => new() { Id = "p", Buttons = buttons.ToList() };

        [Fact]
        public void AcaoDePlugin_EPrivilegiada_InclusiveDentroDeMultiAcao()
        {
            Assert.True(ActionPolicy.IsPrivileged(PluginRig.Action(PluginZip.Counter)));
            Assert.True(ActionPolicy.IsPrivileged(new DeckAction { Type = "PLUGIN" }));
            Assert.True(ActionPolicy.IsPrivileged(new DeckAction
            {
                Type = "multi",
                Parameters = new() { ["steps"] = "[{\"type\":\"plugin\"}]" },
            }));
        }

        [Fact]
        public void Remoto_NaoCriaNemTrocaAAcaoDoPlugin_MasMoveERenomeia()
        {
            var saved = Profile(PluginRig.Button("b1"));

            Assert.NotNull(ActionPolicy.FindRemoteViolation(Profile(PluginRig.Button("b2")), saved));
            Assert.NotNull(ActionPolicy.FindRemoteViolation(Profile(PluginRig.Button("b1", PluginZip.Toggle)), saved));
            var gesture = PluginRig.Button("b1");
            gesture.DoubleTapAction = PluginRig.Action(PluginZip.Counter);
            Assert.NotNull(ActionPolicy.FindRemoteViolation(Profile(gesture), saved));
            Assert.Null(ActionPolicy.FindRemoteViolation(Profile(PluginRig.Button("b1", row: 2, label: "x")), saved));
        }
    }

    public class PluginUrlGateTests
    {
        [Fact]
        public void Limites_PorPluginEGeral()
        {
            var now = new DateTime(2026, 1, 1);
            var opener = new FakeOpener();
            var gate = new UrlGate(opener, () => now);

            for (var i = 0; i < 5; i++)
            {
                Assert.Null(gate.TryOpen("a", "https://example.invalid/" + i));
                Assert.NotNull(gate.TryOpen("a", "https://example.invalid/too-soon"));
                now = now.AddSeconds(3);
            }
            Assert.NotNull(gate.TryOpen("a", "https://example.invalid/sixth"));
            foreach (var plugin in new[] { "b", "c", "d", "e", "f" })
                Assert.Null(gate.TryOpen(plugin, "https://example.invalid/"));
            Assert.NotNull(gate.TryOpen("g", "https://example.invalid/"));
            now = now.AddMinutes(1);
            Assert.Null(gate.TryOpen("a", "https://example.invalid/"));
            Assert.Equal(11, opener.Opened.Count);
        }

        [Theory]
        [InlineData("ftp://example.invalid/")]
        [InlineData("file:///c:/x")]
        [InlineData("\\\\server\\share")]
        [InlineData("//server/share")]
        [InlineData("C:\\Windows\\notepad.exe")]
        [InlineData("ms-settings:")]
        [InlineData("relative/path")]
        [InlineData("https://")]
        [InlineData("")]
        public void SoEnderecoWeb(string url)
        {
            var opener = new FakeOpener();

            Assert.NotNull(new UrlGate(opener).TryOpen("a", url));
            Assert.Empty(opener.Opened);
        }
    }

    public class PluginNodeVersionTests
    {
        [Theory]
        [InlineData("v25.1.0\r\n", 25)]
        [InlineData("v20.0.0", 20)]
        public void LeAVersao(string output, int major) =>
            Assert.Equal(major, SystemNodeLocator.Parse("node.exe", output)!.Major);

        [Fact]
        public void SaidaEstranha_NaoEUmNode() => Assert.Null(SystemNodeLocator.Parse("node.exe", "hello"));
    }
}
