using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DroidDeck.Models;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>
    /// So roda com DROIDDECK_SDPLUGIN apontando para o samples/streamdeck-counter ja compilado
    /// (precisa de Node; ver rollup.config.mjs). Sem isso aparece como ignorado.
    /// </summary>
    public sealed class SdkPluginFactAttribute : FactAttribute
    {
        public const string Variable = "DROIDDECK_SDPLUGIN";

        public SdkPluginFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"set {Variable} to the built sample plugin folder";
        }
    }

    /// <summary>O exemplo, feito com o SDK oficial sem modificacao, rodando no Node do PC.</summary>
    public class StreamDeckPluginEndToEndTests
    {
        private const string PluginId = "com.droiddeck.counter";
        private const string Counter = "com.droiddeck.counter.increment";
        private const string Switch = "com.droiddeck.counter.switch";

        private static string Folder => Environment.GetEnvironmentVariable(SdkPluginFactAttribute.Variable)!;

        /// <summary>O .streamDeckPlugin do exemplo: a pasta compilada, sem os logs de execucoes anteriores.</summary>
        private static byte[] Package()
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var root = Path.GetFullPath(Folder);
                foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (!relative.StartsWith("logs/"))
                        zip.CreateEntryFromFile(file, PluginId + ".sdPlugin/" + relative);
                }
            }
            return ms.ToArray();
        }

        // O exemplo com um perfil que vem junto, montado aqui para nao guardar um zip no repositorio.
        private static byte[] PackageWithProfile()
        {
            var profile = PluginZip.Build(new System.Collections.Generic.Dictionary<string, byte[]>
            {
                ["A.sdProfile/manifest.json"] = Encoding.UTF8.GetBytes(
                    "{\"Name\":\"Sample\",\"Actions\":{\"0,0\":{\"UUID\":\"" + Counter + "\",\"Settings\":{\"count\":7}}}}"),
            });
            using var ms = new MemoryStream();
            ms.Write(Package());
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
            {
                var entry = zip.GetEntry(PluginId + ".sdPlugin/manifest.json")!;
                string manifest;
                using (var reader = new StreamReader(entry.Open())) manifest = reader.ReadToEnd();
                entry.Delete();
                using (var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open()))
                    writer.Write(manifest.Replace("\"Actions\": [",
                        "\"Profiles\": [ { \"Name\": \"profiles/Sample\", \"DeviceType\": 0 } ],\n  \"Actions\": ["));
                using var file = zip.CreateEntry(PluginId + ".sdPlugin/profiles/Sample.streamDeckProfile").Open();
                file.Write(profile);
            }
            return ms.ToArray();
        }

        [SdkPluginFact]
        public async Task PluginDoSdkOficial_AvisosDoSistemaPerfisERecursos()
        {
            await using var rig = new PluginRig
            {
                RealLauncher = new SystemPluginLauncher(),
                RealNode = new SystemNodeLocator(),
            };
            rig.Options = rig.Options with
            {
                IdleStop = TimeSpan.FromSeconds(30),
                ProfileSwitchInterval = TimeSpan.Zero,
            };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            await rig.InstallAsync(PackageWithProfile());
            var profileId = await rig.Manager.InstallProfileAsync(PluginId, "profiles/Sample");

            string Logs() => string.Join("\n", rig.Manager.Logs(PluginId)!.Value.lines);
            async Task Until(Func<bool> condition, string what)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timeout waiting for " + what + "\n" + Logs()
                        + "\n" + string.Join("\n", rig.Manager.Logs(PluginId)!.Value.pluginLog));
                    await Task.Delay(20);
                }
            }
            PluginProfileSwitch[] Switches() => rig.Sent.Select(s => s.payload).OfType<PluginProfileSwitch>().ToArray();

            // O botao do perfil instalado ja aparece com as configuracoes do arquivo.
            var imported = rig.Profiles.GetProfile(profileId!)!.Buttons.Single().Id;
            await Until(() => rig.Look(imported) is { Status: "running", Title: "7" }, "the imported button");

            rig.Processes.Set("droiddeck-sample", "outro");
            await Until(() => Switches().Length == 1, "the switch to the bundled profile");
            Assert.Equal(profileId, Switches()[0].ProfileId);
            rig.Processes.Set("outro");
            await Until(() => Switches().Length == 2, "the way back");
            Assert.Null(Switches()[1].ProfileId);
            await Until(() => Logs().Contains("applicationDidLaunch droiddeck-sample.exe")
                              && Logs().Contains("applicationDidTerminate droiddeck-sample.exe"), "the application events");

            rig.Power.Wake();
            await Until(() => Logs().Contains("systemDidWakeUp"), "the wake up");
            rig.Profiles.SaveLayout(new DeviceLayout { Rows = 4, Columns = 8 });
            await Until(() => Logs().Contains("deviceDidChange 8x4"), "the grid change");
            Assert.DoesNotContain("unsupported command", Logs());
        }

        private static DeckButton Button(string id, string action, int row, int column, string? label = null) => new()
        {
            Id = id, Row = row, Column = column, Label = label, Action = PluginRig.Action(action, PluginId),
        };

        private static string Context(string buttonId, string action) =>
            PluginDataStore.Context(buttonId, "tap", PluginId, action);

        [SdkPluginFact]
        public async Task PluginDoSdkOficial_FuncionaPeloGerente()
        {
            await using var rig = new PluginRig
            {
                RealLauncher = new SystemPluginLauncher(),
                RealNode = new SystemNodeLocator(),
            };
            rig.Options = rig.Options with
            {
                DrainQuiet = TimeSpan.FromMilliseconds(400),
                // Sem limite: um showAlert logo depois do showOk do toque anterior nao pode sumir.
                FeedbackInterval = TimeSpan.Zero,
                IdleStop = TimeSpan.FromSeconds(30),
            };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            var info = await rig.InstallAsync(Package());
            Assert.Equal(PluginId, info.Id);
            Assert.All(info.Actions, a => Assert.StartsWith("data:image/svg+xml;base64,", a.Icon));

            string Logs() => string.Join("\n", rig.Manager.Logs(PluginId)!.Value.lines);
            async Task Until(Func<bool> condition, string what)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timeout waiting for " + what + "\n" + Logs()
                        + "\n" + string.Join("\n", rig.Manager.Logs(PluginId)!.Value.pluginLog));
                    await Task.Delay(20);
                }
            }
            PluginStatusInfo Look(string button) => rig.Look(button) is { } l
                ? new(l.Status, l.Title, l.State, l.Image) : new("", null, -1, null);

            var counter = Button("b1", Counter, 1, 2);
            var toggle = Button("s1", Switch, 0, 0);
            rig.Save(counter, toggle);
            await Until(() => Look("b1") is { Status: "running", Title: "0" } l && l.Image!.StartsWith("data:image/svg+xml;base64,")
                              && Encoding.UTF8.GetString(Convert.FromBase64String(l.Image.Split(',')[1])).Contains(">0</text>"),
                "the first render");
            await Until(() => Logs().Contains("deviceDidConnect DroidDeck 5x3 connected=true"), "the device");
            await Until(() => Logs().Contains("willAppear at 2,1 on DroidDeck"), "the coordinates");

            // titleParametersDidChange: o titulo padrao do manifest e depois o rotulo do usuario.
            await Until(() => Logs().Contains("titleParameters off|middle|0"), "the default title");
            Assert.Equal("off", Look("s1").Title);
            toggle = Button("s1", Switch, 0, 0, "Meu");
            rig.Save(counter, toggle);
            await Until(() => Logs().Contains("titleParameters Meu|middle|0"), "the user title");

            for (var press = 1; press <= 3; press++)
            {
                rig.Press("b1");
                var expected = press.ToString();
                await Until(() => Look("b1") is { Title: var t, State: var s } && t == expected && s == press % 2, "press " + press);
                await Until(() => (int?)rig.Manager.Store(PluginId).Global["presses"] == press, "global settings " + press);
                Assert.Equal(press, (int)rig.Manager.Store(PluginId).Get(Context("b1", Counter))!.Settings["count"]!);
            }
            PluginFeedbackMessage[] Feedback() => rig.Sent.Select(s => s.payload).OfType<PluginFeedbackMessage>().ToArray();
            // showOk nas duas primeiras, showAlert na terceira (mandado depois do setState).
            await Until(() => Feedback().Any(f => f is { ButtonId: "b1", Kind: "alert" }), "showAlert");
            Assert.Contains(Feedback(), f => f is { ButtonId: "b1", Kind: "ok" });
            // Tres openUrl seguidos: o limite deixa passar so o primeiro (ou os espacados).
            Assert.InRange(rig.Opener.Opened.Count, 1, 2);
            Assert.All(rig.Opener.Opened, u => Assert.Equal("https://example.invalid/counter", u.AbsoluteUri));

            // Dois estados: o host alterna ao soltar. E o SDK guarda e le os recursos.
            rig.Press("s1");
            await Until(() => Look("s1") is { State: 1, Title: "resources 1" }, "the switch");
            Assert.Equal("C:\\example\\sound.wav",
                (string?)rig.Manager.Store(PluginId).Get(Context("s1", Switch))!.Resources["file0"]);

            // Copiar: instancia nova, configuracoes copiadas.
            Assert.Equal(StreamDeckConfigService.CopyButtonResult.Ok, rig.Profiles.CopyButton(
                PluginRig.ProfileId, "b1", PluginRig.ProfileId, 2, 4, move: false));
            var copy = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.Single(b => b.Row == 2).Id;
            await Until(() => Look(copy) is { Title: "3", Status: "running" }, "the copy");
            rig.Press(copy);
            await Until(() => Look(copy) is { Title: "4" }, "the copy's own count");
            Assert.Equal("3", Look("b1").Title);

            // Apagar: o setSettings feito no onWillDisappear e guardado.
            rig.Save(counter, toggle);
            await Until(() => (int?)rig.Manager.Store(PluginId).Get(Context(copy, Counter))?.Settings["farewells"] == 1,
                "the farewell of the deleted button");

            // O DroidDeck fecha: despedida guardada. E abre de novo: tudo continua.
            await rig.StopAsync();
            Assert.Equal(1, (int)rig.Manager.Store(PluginId).Get(Context("b1", Counter))!.Settings["farewells"]!);
            Assert.DoesNotContain("example.invalid", File.ReadAllText(Path.Combine(rig.Root, "PluginData", PluginId + ".json")));

            await rig.StartAsync();
            await Until(() => Look("b1") is { Status: "running", Title: "3", State: 1 }, "the restored count");
            await Until(() => Look("s1") is { Status: "running", State: 1 }, "the restored switch");
            rig.Press("b1");
            await Until(() => Look("b1") is { Title: "4", State: 0 }, "the next count");
            await Until(() => (int?)rig.Manager.Store(PluginId).Global["presses"] == 5, "global settings after restart");

            Assert.True(rig.Manager.Restart(PluginId));
            await Until(() => (int?)rig.Manager.Store(PluginId).Get(Context("b1", Counter))!.Settings["farewells"] == 2
                              && Look("b1") is { Status: "running", Title: "4" }, "a manual restart");

            // onDidReceiveSettings nao dispara nas respostas de getSettings().
            Assert.DoesNotContain("didReceiveSettings", Logs());
            Assert.DoesNotContain("ignored ", Logs());
            Assert.True(await rig.Manager.UninstallAsync(PluginId));
            Assert.False(Directory.Exists(Path.Combine(rig.Root, "Plugins", PluginId + ".sdPlugin")));
        }

        private sealed record PluginStatusInfo(string Status, string? Title, int State, string? Image);

        /// <summary>
        /// O SDK oficial conversando com a tela de configuracao: e ele que diz se os formatos
        /// das mensagens do Property Inspector estao certos.
        /// </summary>
        [SdkPluginFact]
        public async Task PluginDoSdkOficial_ConversaComOPropertyInspector()
        {
            await using var rig = new PluginRig
            {
                RealLauncher = new SystemPluginLauncher(),
                RealNode = new SystemNodeLocator(),
            };
            rig.Options = rig.Options with { IdleStop = TimeSpan.FromSeconds(30) };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            var info = await rig.InstallAsync(Package());
            Assert.True(info.Actions.Single(a => a.Id == Counter).HasPropertyInspector);
            string Logs() => string.Join("\n", rig.Manager.Logs(PluginId)!.Value.lines);
            async Task Until(Func<bool> condition, string what)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timeout waiting for " + what + "\n" + Logs()
                        + "\n" + rig.Manager.Store(PluginId).Global.ToJsonString()
                        + "\n" + string.Join("\n", rig.Manager.Logs(PluginId)!.Value.pluginLog));
                    await Task.Delay(20);
                }
            }

            rig.Save(Button("b1", Counter, 0, 0), Button("b2", Counter, 0, 1));
            await Until(() => rig.Look("b1") is { Status: "running", Title: "0" }
                              && rig.Look("b2") is { Status: "running", Title: "0" }, "the first render");
            var context = Context("b1", Counter);
            var store = rig.Manager.Store(PluginId);

            var opened = await rig.Manager.OpenInspectorAsync("b1", "tap", PluginId, Counter, 4787);
            var page = await InspectorTest.GetAsync(opened, "ui/counter.html");
            Assert.Equal(200, page.status);
            Assert.Contains("counter.js", page.body);
            var inspector = await FakeInspector.OpenAsync(opened);
            await Until(() => Logs().Contains("propertyInspectorDidAppear " + context), "ui.onDidAppear");

            // sendToPlugin -> onSendToPlugin -> sendToPropertyInspector.
            await inspector.CommandAsync("sendToPlugin", new System.Text.Json.Nodes.JsonObject { ["kind"] = "status" });
            await Until(() => inspector.Count("sendToPropertyInspector") == 1, "the plugin reply");
            Assert.Equal(context, (string?)inspector.Last("sendToPropertyInspector")!["context"]);
            Assert.Equal(0, (int)inspector.Last("sendToPropertyInspector")!["payload"]!["count"]!);
            Assert.Contains($"sendToPlugin {context} {{\"kind\":\"status\"}}", Logs());

            // setSettings na tela -> onDidReceiveSettings no plugin, que redesenha a tecla; e o
            // proximo toque usa o passo novo (o cache do SDK foi atualizado).
            await inspector.CommandAsync("setSettings",
                new System.Text.Json.Nodes.JsonObject { ["step"] = 5, ["count"] = 2 });
            await Until(() => Logs().Contains("didReceiveSettings {\"step\":5,\"count\":2}"), "onDidReceiveSettings");
            await Until(() => rig.Look("b1") is { Title: "2" }, "the redraw");
            rig.Press("b1");
            await Until(() => rig.Look("b1") is { Title: "7" }, "the new step");
            // O plugin mudou as configuracoes (e avisou a tela aberta).
            await Until(() => inspector.Received.Any(m => (string?)m["event"] == "didReceiveSettings"
                && (int?)m["payload"]!["settings"]!["count"] == 7), "setSettings from the plugin");
            await Until(() => inspector.Received.Any(m => (string?)m["event"] == "sendToPropertyInspector"
                && (int?)m["payload"]!["count"] == 7), "the report after the press");
            // E as globais do plugin (presses) chegam na tela.
            await Until(() => inspector.Received.Any(m => (string?)m["event"] == "didReceiveGlobalSettings"
                && (int?)m["payload"]!["settings"]!["presses"] == 1), "global settings from the plugin");

            await inspector.CommandAsync("setGlobalSettings",
                new System.Text.Json.Nodes.JsonObject { ["note"] = "oi", ["presses"] = 1 });
            await Until(() => Logs().Contains("didReceiveGlobalSettings {\"note\":\"oi\",\"presses\":1}"),
                "onDidReceiveGlobalSettings");
            rig.Press("b1");
            await Until(() => (int?)store.Global["presses"] == 2 && (string?)store.Global["note"] == "oi",
                "the plugin kept the note");

            await inspector.CommandAsync("sendToPlugin", new System.Text.Json.Nodes.JsonObject { ["kind"] = "reset" });
            await Until(() => rig.Look("b1") is { Title: "0" } && (int?)store.Get(context)!.Settings["count"] == 0, "reset");

            await inspector.DisposeAsync();
            await Until(() => Logs().Contains("propertyInspectorDidDisappear " + context), "ui.onDidDisappear");
            Assert.Equal("0", rig.Look("b2")!.Title);
            Assert.DoesNotContain("ignored ", Logs());
        }

        [SdkPluginFact]
        public async Task PluginDoSdkOficial_SegurarEMultiAcao()
        {
            await using var rig = new PluginRig
            {
                RealLauncher = new SystemPluginLauncher(),
                RealNode = new SystemNodeLocator(),
            };
            rig.Options = rig.Options with { IdleStop = TimeSpan.FromSeconds(30), FeedbackInterval = TimeSpan.Zero };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            await rig.InstallAsync(Package());

            string Logs() => string.Join("\n", rig.Manager.Logs(PluginId)!.Value.lines);
            async Task Until(Func<bool> condition, string what)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timeout waiting for " + what + "\n" + Logs()
                        + "\n" + string.Join("\n", rig.Manager.Logs(PluginId)!.Value.pluginLog));
                    await Task.Delay(20);
                }
            }

            var multi = new DeckButton
            {
                Id = "sdk-multi", Row = 1, Column = 0,
                Action = new DeckAction
                {
                    Type = "multi",
                    Parameters = new()
                    {
                        ["steps"] = "[{\"type\":\"plugin\",\"parameters\":{\"plugin\":\"" + PluginId + "\",\"action\":\""
                            + Switch + "\",\"instance\":\"sw\",\"state\":\"1\"}},"
                            + "{\"type\":\"plugin\",\"parameters\":{\"plugin\":\"" + PluginId + "\",\"action\":\""
                            + Counter + "\",\"instance\":\"ct\"}}]",
                    },
                },
            };
            rig.Save(Button("sdk-hold", Counter, 0, 0), multi);
            var held = Context("sdk-hold", Counter);
            var stepSwitch = PluginDataStore.Context("sdk-multi", "tap:i-sw", PluginId, Switch);
            var stepCounter = PluginDataStore.Context("sdk-multi", "tap:i-ct", PluginId, Counter);
            await Until(() => rig.Look("sdk-hold") is { Status: "running", Title: "0" }, "the first render");
            await Until(() => Logs().Contains("willAppear in a multi-action on DroidDeck"), "the step");

            // Segurar: o SDK recebe o keyDown e so recebe o keyUp quando soltamos.
            rig.Manager.HoldDown("celular", "sdk-hold",
                rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.First(b => b.Id == "sdk-hold").Action!);
            await Until(() => Logs().Contains($"keyDown {held} multi=false desired=undefined"), "keyDown");
            await Until(() => rig.Look("sdk-hold") is { Title: "1" }, "the count while held");
            await Task.Delay(500);
            Assert.DoesNotContain("keyUp " + held, Logs());
            rig.Manager.ReleaseHold("celular", "sdk-hold");
            await Until(() => Logs().Contains($"keyUp {held} multi=false desired=undefined"), "keyUp");

            // A multi-acao: o SDK entrega os dois passos, com o estado escolhido.
            var executor = new ActionExecutorService(Microsoft.Extensions.Logging.Abstractions.NullLogger<ActionExecutorService>.Instance,
                new DroidDeck.Actions.IActionProvider[]
                {
                    new PluginActionProvider(rig.Manager),
                    new DroidDeck.Actions.Providers.MultiProvider(
                        Microsoft.Extensions.Logging.Abstractions.NullLogger<DroidDeck.Actions.Providers.MultiProvider>.Instance,
                        new Conditions(Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions
                            .BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection()))),
                });
            await executor.ExecuteActionAsync(
                rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.First(b => b.Id == "sdk-multi").Action!, "sdk-multi");
            await Until(() => Logs().Contains($"keyDown {stepSwitch} multi=true desired=1"), "the switch step");
            await Until(() => Logs().Contains($"keyUp {stepCounter} multi=true desired=0"), "the counter step");
            await Until(() => (int?)rig.Manager.Store(PluginId).Get(stepCounter)!.Settings["count"] == 1, "its own settings");
            Assert.Equal(1, (int)rig.Manager.Store(PluginId).Get(held)!.Settings["count"]!);
            Assert.Null(rig.Look("sdk-multi"));
            Assert.DoesNotContain("ignored ", Logs());
        }

        /// <summary>
        /// Um dial feito com o SDK oficial: e ele que diz se os formatos dos eventos de dial e
        /// dos comandos de feedback estao certos.
        /// </summary>
        [SdkPluginFact]
        public async Task PluginDoSdkOficial_Dial()
        {
            const string Level = "com.droiddeck.counter.dial";
            await using var rig = new PluginRig
            {
                RealLauncher = new SystemPluginLauncher(),
                RealNode = new SystemNodeLocator(),
            };
            rig.Options = rig.Options with { IdleStop = TimeSpan.FromSeconds(30) };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            var info = await rig.InstallAsync(Package());
            Assert.True(info.Actions.Single(a => a.Id == Level) is { Dial: true, Supported: false });

            string Logs() => string.Join("\n", rig.Manager.Logs(PluginId)!.Value.lines);
            async Task Until(Func<bool> condition, string what)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timeout waiting for " + what + "\n" + Logs()
                        + "\n" + System.Text.Json.JsonSerializer.Serialize(rig.Look("sdk-dial"))
                        + "\n" + string.Join("\n", rig.Manager.Logs(PluginId)!.Value.pluginLog));
                    await Task.Delay(20);
                }
            }
            PluginDialItem? Item(string key) => rig.Look("sdk-dial")?.Dial?.Items.FirstOrDefault(i => i.Key == key);
            string Keys() => string.Join(",", rig.Look("sdk-dial")?.Dial?.Items.Select(i => i.Key) ?? Array.Empty<string>());
            string Svg(PluginDialItem? item) => item?.Image is { } image && image.StartsWith("data:image/svg+xml;base64,")
                ? Encoding.UTF8.GetString(Convert.FromBase64String(image.Split(',')[1])) : "";

            var button = Button("sdk-dial", Level, 1, 2);
            button.Action!.Parameters["controller"] = "Encoder";
            rig.Save(button);
            await Until(() => Item("value")?.Text == "50%" && Item("indicator") is { Value: 50, Opacity: 1 },
                "the first feedback");
            Assert.Contains("dial willAppear Encoder at 2,0", Logs());
            Assert.Equal("title,icon,value,indicator", Keys());
            Assert.Equal("Level", Item("title")!.Text);
            Assert.Equal("Mute", rig.Look("sdk-dial")!.Dial!.Triggers!.Push);

            rig.Manager.Rotate("sdk-dial", 3);
            await Until(() => Item("value")?.Text == "53%", "the rotation");
            Assert.Contains("dialRotate ticks=3 pressed=false", Logs());

            // Apertar, girar apertado e soltar: de 10 em 10, sem mudar o mudo.
            var action = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.First(b => b.Id == "sdk-dial").Action!;
            rig.Manager.HoldDown("celular", "sdk-dial", action);
            await Until(() => Logs().Contains("dialDown Encoder"), "dialDown");
            rig.Manager.Rotate("sdk-dial", -2);
            await Until(() => Item("value")?.Text == "33%", "the pressed rotation");
            Assert.Contains("dialRotate ticks=-2 pressed=true", Logs());
            Assert.DoesNotContain("dialUp", Logs());
            // A conexao cai: o PC solta o dial.
            rig.Manager.ReleaseHoldOwner("celular");
            await Until(() => Logs().Contains("dialUp Encoder"), "dialUp");

            // Um toque pelo /press (app antigo): apertar e soltar, que no exemplo muda o mudo.
            rig.Press("sdk-dial");
            await Until(() => Item("value")?.Text == "mute" && Item("indicator") is { Opacity: 0.3 }, "mute");

            // setFeedbackLayout para o arquivo do plugin.
            rig.Manager.Touch("sdk-dial", 120, 45, hold: false);
            await Until(() => Keys() == "title,icon,value,level" && Item("level") is { Value: 33 }
                              && Item("value")?.Text == "mute", "the custom layout");
            Assert.Contains("touchTap 120,45 hold=false", Logs());
            Assert.Equal(34, Item("value")!.FontSize);
            Assert.Equal("0:#204cfe,0.5:#ffff00,1:#ff0000", Item("level")!.BarBackground);

            // Toque longo: setTitle, setImage com um arquivo do plugin e setTriggerDescription.
            rig.Manager.Touch("sdk-dial", 10, 10, hold: true);
            await Until(() => Item("value")?.Text == "0%" && Item("title")?.Text == "Reset"
                              && rig.Look("sdk-dial")!.Dial!.Triggers is { Rotate: "Level from zero", Touch: null },
                "the long touch");
            await Until(() => Svg(Item("icon")).Contains("<svg"), "setImage");
            Assert.Contains("touchTap 10,10 hold=true", Logs());

            // Sem argumento, setTriggerDescription volta ao manifest.
            rig.Manager.Touch("sdk-dial", 1, 1, hold: false);
            await Until(() => Keys() == "title,icon,value,indicator"
                              && rig.Look("sdk-dial")!.Dial!.Triggers?.Touch == "Change layout", "back to $B1");

            Assert.DoesNotContain("ignored ", Logs());
            Assert.DoesNotContain("unsupported command", Logs());
        }

        [SdkPluginFact]
        public async Task PluginDoSdkOficial_RecusaVersaoAbaixoDe71()
        {
            await using var host = new PluginHost(PluginManifest.Load(Folder),
                new PluginHostOptions { ApplicationVersion = "6.9.0.0" });

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

            // O SDK captura a excecao: sai com codigo 0, sem nada no stderr. O motivo so existe no
            // arquivo de log que ele escreve dentro da pasta do plugin, que o gerente anexa.
            Assert.Contains("exited with code 0", error.Message);
            Assert.Contains(PluginLogFiles.Tail(Folder, 50), line => line.Contains("ERR_NOT_SUPPORTED"));
        }
    }
}
