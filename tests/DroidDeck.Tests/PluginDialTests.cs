using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DroidDeck.Lib;
using DroidDeck.Models;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>Layouts da tela do dial: os embutidos e o que um plugin pode mandar.</summary>
    public class PluginLayoutTests
    {
        private static PluginLayout? FromFile(string json, out string? error, string name = "layouts/test.json",
            string load = "layouts/test.json")
        {
            var folder = System.IO.Directory.CreateTempSubdirectory("droiddeck-layout-");
            try
            {
                var path = System.IO.Path.Combine(folder.FullName, name);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllText(path, json);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder.FullName, "dot.png"), PluginZip.Png(4, 4));
                return PluginLayout.Load(load, folder.FullName, out error);
            }
            finally { folder.Delete(recursive: true); }
        }

        private static string Items(params string[] items) =>
            "{\"id\":\"t\",\"items\":[" + string.Join(",", items) + "]}";

        private static string Item(string key, string rect = "[0,0,10,10]", string type = "text", string extra = "") =>
            $"{{\"key\":\"{key}\",\"type\":\"{type}\",\"rect\":{rect}{extra}}}";

        [Theory]
        [InlineData("$X1", "title,icon")]
        [InlineData("$A0", "full-canvas,title,canvas")]
        [InlineData("$A1", "title,icon,value")]
        [InlineData("$B1", "title,icon,value,indicator")]
        [InlineData("$B2", "title,icon,value,indicator")]
        [InlineData("$C1", "title,icon1,icon2,indicator1,indicator2")]
        public void Embutidos_TemAsChavesDoGuiaOficial(string name, string keys)
        {
            var layout = PluginLayout.Load(name, ".", out var error);

            Assert.Null(error);
            Assert.Equal(keys.Split(','), layout!.Items.Select(i => i.Key));
        }

        [Fact]
        public void Embutidos_RetangulosEEstilos()
        {
            string Rect(string layout, string key)
            {
                var item = PluginLayout.Load(layout, ".", out _)!.Item(key)!;
                return $"{item.Type} {item.X},{item.Y},{item.Width},{item.Height}";
            }

            Assert.Equal("text 16,10,136,24", Rect("$X1", "title"));
            Assert.Equal("pixmap 76,40,48,48", Rect("$X1", "icon"));
            Assert.Equal("pixmap 0,0,200,100", Rect("$A0", "full-canvas"));
            Assert.Equal("pixmap 16,34,136,54", Rect("$A0", "canvas"));
            Assert.Equal("text 76,40,108,32", Rect("$A1", "value"));
            Assert.Equal("bar 76,74,108,12", Rect("$B1", "indicator"));
            Assert.Equal("gbar 76,74,108,20", Rect("$B2", "indicator"));
            Assert.Equal("pixmap 16,68,24,24", Rect("$C1", "icon2"));
            Assert.Equal("bar 48,74,136,12", Rect("$C1", "indicator2"));

            var gradient = PluginLayout.Load("$B2", ".", out _)!.Item("indicator")!.Props;
            Assert.Equal("0:#ff0000,0.33:#a6d4ec,0.66:#f4b675,1:#00ff00", gradient.BarBackground);
            Assert.Equal(12, gradient.BarHeight);
            var title = PluginLayout.Load("$A1", ".", out _)!.Item("title")!.Props;
            Assert.Equal(("left", 16, 600), (title.Alignment, title.FontSize, title.FontWeight));
        }

        [Fact]
        public void DeArquivo_ValidoEComImagemDaPasta()
        {
            var layout = FromFile(Items(
                    Item("a", "[0,0,200,100]", "pixmap", ",\"value\":\"dot.png\""),
                    Item("b", "[10,10,50,20]", "text", ",\"zOrder\":2,\"color\":\"Pink\",\"value\":\"oi\"")),
                out var error);

            Assert.Null(error);
            Assert.EndsWith("dot.png", layout!.Item("a")!.Props.Value);
            Assert.Equal("#ffc0cb", layout.Item("b")!.Props.Color);
        }

        public static IEnumerable<object[]> BadLayouts() => new[]
        {
            new object[] { "[]" },
            new object[] { "{}" },
            new object[] { "{\"items\":[]}" },
            new object[] { "isto nao e json" },
            new object[] { Items(Item("a", "[0,0,201,10]")) },
            new object[] { Items(Item("a", "[195,0,10,10]")) },
            new object[] { Items(Item("a", "[0,95,10,10]")) },
            new object[] { Items(Item("a", "[-1,0,10,10]")) },
            new object[] { Items(Item("a", "[0,0,0,10]")) },
            new object[] { Items(Item("a", "[0.5,0,10,10]")) },
            new object[] { Items(Item("a", "[0,0,10]")) },
            new object[] { Items(Item("a"), Item("a", "[20,20,10,10]")) },
            new object[] { Items(Item("a"), Item("b", "[5,5,10,10]")) },
            new object[] { Items(Item("com espaco")) },
            new object[] { Items(Item("a", type: "iframe")) },
            new object[] { Items(Enumerable.Range(0, PluginLayout.MaxItems + 1)
                .Select(i => Item("k" + i, $"[{i},0,1,1]")).ToArray()) },
            new object[] { "{\"controller\":\"Neo\",\"items\":[" + Item("a") + "]}" },
            new object[] { "{\"items\":[" + Item("a") + "],\"x\":\"" + new string('x', PluginLayout.MaxFileBytes) + "\"}" },
            new object[] { Items(Item("a", extra: ",\"font\":" + string.Concat(Enumerable.Repeat("{\"a\":", 20))
                                                   + "1" + new string('}', 20))) },
            new object[] { Items("{\"key\":\"a\",\"key\":\"b\",\"type\":\"text\",\"rect\":[0,0,1,1]}") },
        };

        [Theory]
        [MemberData(nameof(BadLayouts))]
        public void DeArquivo_Recusado(string json)
        {
            Assert.Null(FromFile(json, out var error));
            Assert.NotNull(error);
        }

        [Theory]
        [InlineData("../test.json")]
        [InlineData("layouts/../../test.json")]
        [InlineData("C:\\Windows\\win.ini")]
        [InlineData("\\\\servidor\\share\\a.json")]
        [InlineData("layouts/test.json:stream")]
        [InlineData("http://example.invalid/a.json")]
        [InlineData("layouts/nao-existe.json")]
        [InlineData("$Z9")]
        [InlineData("dot.png")]
        public void Caminho_NaoSaiDaPasta(string name)
        {
            Assert.Null(FromFile(Items(Item("a")), out _, load: name));
        }

        [Fact]
        public void ImagemDeFora_NaoEntra()
        {
            var layout = FromFile(Items(
                Item("a", "[0,0,10,10]", "pixmap", ",\"value\":\"http://example.invalid/a.png\""),
                Item("b", "[20,0,10,10]", "pixmap", ",\"value\":\"../../a.png\""),
                Item("c", "[40,0,10,10]", "pixmap", ",\"value\":\"C:\\\\Windows\\\\a.png\"")), out _);

            Assert.All(layout!.Items, i => Assert.Null(i.Props.Value));
        }

        [Theory]
        [InlineData("#abc", "#aabbcc")]
        [InlineData("#A0B1C2", "#a0b1c2")]
        [InlineData("white", "#ffffff")]
        [InlineData("darkGray", "#a9a9a9")]
        [InlineData("transparent", "transparent")]
        [InlineData("#12345", null)]
        [InlineData("#11223344", null)]
        [InlineData("url(http://example.invalid)", null)]
        [InlineData("rgb(1,2,3)", null)]
        [InlineData("ActiveBorder", null)]
        [InlineData("naoexiste", null)]
        public void Cores(string input, string? expected) => Assert.Equal(expected, PluginLayout.Solid(input));

        [Fact]
        public void Propriedades_ForaDoLimiteSaoIgnoradasUmaAUma()
        {
            var bar = PluginLayout.Read("gbar", JsonNode.Parse(
                """
                {"value":1e308,"range":{"min":10,"max":10},"subtype":9,"border_w":-1,"bar_h":5000,"opacity":3,
                 "zOrder":701,"enabled":"yes","bar_fill_c":"0:red,0.5:blue,2:green","background":"0:#000,1:#fff",
                 "bar_bg_c":"0:#000,0:#000,0:#000,0:#000,0:#000,0:#000,0:#000,0:#000,1:#000","bar_border_c":"red"}
                """)!.AsObject(), _ => null);

            Assert.Equal(new PluginItemProps { Background = "0:#000000,1:#ffffff", BarBorder = "#ff0000" }, bar);

            var text = PluginLayout.Read("text", new JsonObject
            {
                ["value"] = "a\u0000b\u001b[31mc\n" + new string('x', 1000),
                ["alignment"] = "justify",
                ["font"] = new JsonObject { ["size"] = 100000, ["weight"] = 50 },
                ["text-overflow"] = "scroll",
            }, _ => null);
            Assert.StartsWith("ab[31mc\n", text.Value);
            Assert.Equal(PluginLayout.MaxTextChars, text.Value!.Length);
            Assert.Null(text.Alignment);
            Assert.Null(text.FontSize);
            Assert.Null(text.FontWeight);
            Assert.Null(text.Overflow);
        }

        [Fact]
        public void Manifest_LeOEncoder()
        {
            var action = PluginZip.Manifest().Replace("\"Controllers\": [ \"Encoder\" ],",
                "\"Controllers\": [ \"Encoder\" ], \"Encoder\": { \"layout\": \"$B1\", \"Icon\": \"imgs/action\", "
                + "\"background\": \"imgs/even\", \"TriggerDescription\": { \"Rotate\": \"Volume\\nlinha\", "
                + "\"Push\": \"" + new string('p', 500) + "\", \"LongTouch\": \"  \" } },");
            var folder = System.IO.Directory.CreateTempSubdirectory("droiddeck-manifest-");
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(folder.FullName, "bin"));
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder.FullName, "bin", "plugin.js"), "");
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder.FullName, "manifest.json"), action);
                var dial = PluginManifest.Load(folder.FullName).Action(PluginZip.Dial)!;

                Assert.True(dial.SupportsDial);
                Assert.False(dial.SupportsKeys);
                Assert.Equal(("$B1", "imgs/action", "imgs/even"),
                    (dial.Encoder.Layout, dial.Encoder.Icon, dial.Encoder.Background));
                Assert.Equal("Volume linha", dial.Encoder.Triggers!.Rotate);
                Assert.Equal(PluginDialTriggers.MaxChars, dial.Encoder.Triggers.Push!.Length);
                Assert.Null(dial.Encoder.Triggers.LongTouch);
            }
            finally { folder.Delete(recursive: true); }
        }
    }

    /// <summary>O host e o gerente com um plugin falso e botoes que sao dials.</summary>
    public class PluginDialTests
    {
        // Os ids sao unicos por teste: o estado dos botoes de dois estados mora num arquivo.
        private static string NewId() => "dial-" + Guid.NewGuid().ToString("N");

        private const string CustomLayout =
            """
            {"id":"custom","items":[
              {"key":"title","type":"text","rect":[0,0,200,24]},
              {"key":"picture","type":"pixmap","rect":[0,24,100,60]},
              {"key":"level","type":"gbar","rect":[0,84,200,16],"range":{"min":-10,"max":10}}
            ]}
            """;

        private static byte[] Package()
        {
            var manifest = PluginZip.Manifest().Replace("\"Controllers\": [ \"Encoder\" ],",
                "\"Controllers\": [ \"Encoder\" ], \"Icon\": \"imgs/action\", \"Encoder\": { \"layout\": \"$B1\", "
                + "\"TriggerDescription\": { \"Rotate\": \"Ajusta\", \"Push\": \"Muda\" } },");
            var files = PluginZip.Files(manifest);
            files["com.example.fake.sdPlugin/layouts/custom.json"] = Encoding.UTF8.GetBytes(CustomLayout);
            files["com.example.fake.sdPlugin/layouts/bad.json"] = Encoding.UTF8.GetBytes(
                "{\"items\":[{\"key\":\"a\",\"type\":\"text\",\"rect\":[0,0,999,9]}]}");
            return PluginZip.Build(files);
        }

        private static DeckButton Dial(string id, string action = PluginZip.Dial, int row = 1, int column = 2,
            string? label = null)
        {
            var button = PluginRig.Button(id, action, row, column, label);
            button.Action!.Parameters["controller"] = "Encoder";
            button.ColumnSpan = 2;
            button.RowSpan = 2;
            return button;
        }

        private static async Task<(HoldRig hold, FakePlugin plugin, string id, string context)> OneDialAsync(
            Func<PluginManagerOptions, PluginManagerOptions>? options = null)
        {
            var hold = await HoldRig.StartedAsync(options, Package());
            var id = NewId();
            hold.Rig.Save(Dial(id));
            var context = PluginRig.Context(id, PluginZip.Dial);
            var plugin = await hold.Rig.AppearedAsync(context);
            return (hold, plugin, id, context);
        }

        private static PluginDialItem? Item(PluginRig rig, string button, string key) =>
            rig.Look(button)?.Dial?.Items.FirstOrDefault(i => i.Key == key);

        private static string[] Dials(FakePlugin plugin) =>
            plugin.Received.Where(m => ((string)m["event"]!) is "dialDown" or "dialUp" or "dialRotate" or "touchTap"
                    or "keyDown" or "keyUp")
                .Select(m => (string)m["event"]!).ToArray();

        [Fact]
        public async Task WillAppear_EncoderNaLinhaZero_ComATelaDoManifest()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;

            var payload = plugin.Last("willAppear", context)["payload"]!;
            Assert.Equal("Encoder", (string?)payload["controller"]);
            Assert.Equal(0, (int)payload["coordinates"]!["row"]!);
            Assert.Equal(2, (int)payload["coordinates"]!["column"]!);
            Assert.False((bool)payload["isInMultiAction"]!);
            Assert.Equal("Encoder",
                (string?)plugin.Last("titleParametersDidChange", context)["payload"]!["controller"]);

            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)?.Dial != null, "the dial screen");
            var look = hold.Rig.Look(id)!;
            Assert.Equal(new[] { "title", "icon", "value", "indicator" }, look.Dial!.Items.Select(i => i.Key));
            Assert.Equal("Dial", look.Title);
            Assert.Equal("Dial", Item(hold.Rig, id, "title")!.Text);
            // O icone da acao enquanto o plugin nao manda outro; serve tambem a um app antigo.
            Assert.StartsWith("data:image/png;base64,", Item(hold.Rig, id, "icon")!.Image);
            Assert.Equal((0d, 0d, 100d), (Item(hold.Rig, id, "indicator")!.Value, Item(hold.Rig, id, "indicator")!.Min,
                Item(hold.Rig, id, "indicator")!.Max));
            Assert.Equal(new PluginDialTriggers("Ajusta", "Muda"), look.Dial.Triggers);
            Assert.True(hold.Rig.Manager.GetState().Dials);
        }

        [Fact]
        public async Task ApertarEGirar_PressedVemDoPc()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;

            hold.Rig.Manager.Rotate(id, 3);
            await hold.Rig.UntilAsync(() => Dials(plugin).Length == 1, "rotate");
            var turn = plugin.Last("dialRotate", context)["payload"]!;
            Assert.Equal((3, false, "Encoder"), ((int)turn["ticks"]!, (bool)turn["pressed"]!, (string?)turn["controller"]));
            Assert.NotNull(turn["settings"]);
            Assert.NotNull(turn["resources"]);
            Assert.Null(turn["state"]);
            Assert.Null(turn["isInMultiAction"]);

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => Dials(plugin).Length == 2, "dialDown");
            hold.Rig.Manager.Rotate(id, -2);
            await hold.Rig.UntilAsync(() => Dials(plugin).Length == 3, "pressed rotate");
            turn = plugin.Last("dialRotate", context)["payload"]!;
            Assert.Equal((-2, true), ((int)turn["ticks"]!, (bool)turn["pressed"]!));
            await Task.Delay(200);
            hold.Holds.Up("celular", id);
            await hold.Rig.UntilAsync(() => Dials(plugin).Length == 4, "dialUp");
            Assert.Equal(new[] { "dialRotate", "dialDown", "dialRotate", "dialUp" }, Dials(plugin));
            Assert.Equal(0, (int)plugin.Last("dialUp", context)["payload"]!["coordinates"]!["row"]!);
        }

        [Fact]
        public async Task ToqueNaTela_PosicaoLimitada()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;

            hold.Rig.Manager.Touch(id, 150, 40, hold: false);
            hold.Rig.Manager.Touch(id, -50, 100000, hold: true);
            await hold.Rig.UntilAsync(() => plugin.Events("touchTap").Count == 2, "taps");

            var taps = plugin.Received.Where(m => (string?)m["event"] == "touchTap")
                .Select(m => m["payload"]!.AsObject()).ToList();
            Assert.Equal("[150,40]", taps[0]["tapPos"]!.ToJsonString());
            Assert.False((bool)taps[0]["hold"]!);
            Assert.Equal("[0,99]", taps[1]["tapPos"]!.ToJsonString());
            Assert.True((bool)taps[1]["hold"]!);
        }

        [Fact]
        public async Task GirosSeguidos_SeSomam_ENaoInundamOPlugin()
        {
            var (hold, plugin, id, _) = await OneDialAsync(o => o with
            {
                RotateInterval = TimeSpan.FromMilliseconds(200),
            });
            await using var __ = hold;

            for (var i = 0; i < 60; i++) hold.Rig.Manager.Rotate(id, 1);
            int Total() => plugin.Received.Where(m => (string?)m["event"] == "dialRotate")
                .Sum(m => (int)m["payload"]!["ticks"]!);
            await hold.Rig.UntilAsync(() => Total() == 60, "all the ticks");

            Assert.InRange(plugin.Events("dialRotate").Count, 1, 4);
        }

        [Fact]
        public async Task TicksDeUmPedido_TemTeto_EZeroNaoVaiAoPlugin()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;

            hold.Rig.Manager.Rotate(id, 0);
            hold.Rig.Manager.Rotate(id, int.MinValue);
            await hold.Rig.UntilAsync(() => plugin.Events("dialRotate").Count == 1, "rotate");
            await Task.Delay(150);

            Assert.Single(plugin.Events("dialRotate"));
            Assert.Equal(-PluginManager.MaxTicksPerRequest,
                (int)plugin.Last("dialRotate", context)["payload"]!["ticks"]!);
        }

        [Fact]
        public async Task ConexaoQueCai_PrazoEReinicio_SoltamODial()
        {
            var (hold, plugin, id, _) = await OneDialAsync(o => o with { HoldLease = TimeSpan.FromMilliseconds(600) });
            await using var __ = hold;
            string[] Presses(FakePlugin p) => p.Events("dialDown", "dialUp").Select(e => e.Split(':')[0]).ToArray();

            hold.Holds.Down("caiu", id);
            await hold.Rig.UntilAsync(() => Presses(plugin).Length == 1, "down");
            hold.Holds.ReleaseOwner("caiu");
            await hold.Rig.UntilAsync(() => Presses(plugin).Length == 2, "up after the drop");

            hold.Holds.Down("travou", id);
            await hold.Rig.UntilAsync(() => Presses(plugin).Length == 4, "up after the lease");

            hold.Holds.Down("reinicio", id);
            await hold.Rig.UntilAsync(() => Presses(plugin).Length == 5, "down before restart");
            hold.Rig.Manager.Restart(PluginZip.Id);
            await hold.Rig.UntilAsync(() => Presses(plugin).Length == 6 && hold.Rig.Launcher.Launched.Count == 2,
                "up before the restart");
            Assert.Equal(new[] { "dialDown", "dialUp", "dialDown", "dialUp", "dialDown", "dialUp" }, Presses(plugin));
        }

        [Fact]
        public async Task DialApertado_QueViraTecla_SobeESaiAntes()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;
            var button = Dial(id, PluginZip.Toggle);
            hold.Rig.Save(button);
            var toggle = PluginRig.Context(id, PluginZip.Toggle);
            await hold.Rig.UntilAsync(() => plugin.Events("titleParametersDidChange").Contains("titleParametersDidChange:" + toggle),
                "the dial of the other action");

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("dialDown").Count == 1, "down");
            // A mesma acao, agora como tecla: o contexto e o mesmo.
            button = PluginRig.Button(id, PluginZip.Toggle, 1, 2);
            hold.Rig.Save(button);

            await hold.Rig.UntilAsync(() => plugin.Events("willAppear").Count(e => e.EndsWith(toggle)) == 2, "reappear");
            var order = plugin.Received.Where(m => (string?)m["context"] == toggle
                    && (string?)m["event"] is "dialDown" or "dialUp" or "willDisappear" or "willAppear")
                .Select(m => (string)m["event"]!).ToArray();
            Assert.Equal(new[] { "willAppear", "dialDown", "dialUp", "willDisappear", "willAppear" }, order);
            Assert.Equal("Keypad", (string?)plugin.Last("willAppear", toggle)["payload"]!["controller"]);
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id) is { Dial: null, Status: "running" }, "the key look");

            // Girar uma tecla nao existe.
            hold.Rig.Manager.Rotate(id, 5);
            await Task.Delay(200);
            Assert.Empty(plugin.Events("dialRotate"));
        }

        [Fact]
        public async Task ToqueComum_NumDial_ApertaESolta()
        {
            // O que um app antigo (ou uma automacao) faz: /press no botao.
            var (hold, plugin, id, _) = await OneDialAsync();
            await using var __ = hold;

            hold.Rig.Press(id);
            await hold.Rig.UntilAsync(() => Dials(plugin).Length == 2, "press");

            Assert.Equal(new[] { "dialDown", "dialUp" }, Dials(plugin));
        }

        [Fact]
        public async Task DialComDoisEstadosOuToqueLongo_ContinuaSegurandoSemAlternar()
        {
            var (hold, plugin, id, _) = await OneDialAsync();
            await using var __ = hold;
            var button = Dial(id);
            button.Toggle = true;
            button.LongPressAction = new DeckAction { Type = "media" };
            hold.Rig.Save(button);
            Assert.True(PluginHoldService.CanHold(button));

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("dialDown").Count == 1, "down");
            await Task.Delay(150);
            Assert.Empty(plugin.Events("dialUp"));
            Assert.False(hold.Toggles.IsOn(id));
            hold.Holds.Up("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("dialUp").Count == 1, "up");
        }

        [Fact]
        public async Task AcaoSemOController_FicaIndisponivel()
        {
            await using var hold = await HoldRig.StartedAsync(package: Package());
            var rig = hold.Rig;
            // So tecla num dial; so dial numa tecla; dial no toque longo; dial num passo.
            var keyOnDial = Dial("a", PluginZip.Counter);
            var dialOnKey = PluginRig.Button("b", PluginZip.Dial, 0, 1);
            var longPress = PluginRig.Button("c", PluginZip.Counter, 0, 2);
            longPress.LongPressAction = Dial("x").Action;
            var multi = new DeckButton
            {
                Id = "d", Row = 0, Column = 3,
                Action = new DeckAction
                {
                    Type = "multi",
                    Parameters = new()
                    {
                        ["steps"] = "[{\"type\":\"plugin\",\"parameters\":{\"plugin\":\"com.example.fake\",\"action\":\""
                                    + PluginZip.Dial + "\",\"controller\":\"Encoder\",\"instance\":\"s\"}}]",
                    },
                },
            };
            rig.Save(keyOnDial, dialOnKey, longPress, multi);

            await rig.UntilAsync(() => rig.Look("a")?.Status == "unavailable" && rig.Look("b")?.Status == "unavailable"
                && rig.Look("c", "longPress")?.Status == "unavailable" && rig.Look("c")?.Status == "running", "looks");
            rig.Manager.Rotate("a", 1);
            rig.Manager.Rotate("b", 1);
            rig.Manager.Rotate("c", 1);
            rig.Manager.Rotate("d", 1);
            rig.Manager.Rotate("nao-existe", 1);
            rig.Manager.Touch(null, 1, 1, false);
            await Task.Delay(300);
            var plugin = rig.Launcher.Current;
            Assert.Empty(plugin.Events("dialRotate", "touchTap"));
            Assert.Single(plugin.Events("willAppear"));
        }

        [Fact]
        public async Task GiroAntigo_NaoERepetidoQuandoOPluginSobe()
        {
            await using var hold = await HoldRig.StartedAsync(o => o with
            {
                DialTimeout = TimeSpan.FromMilliseconds(100),
            }, Package());
            var rig = hold.Rig;
            var id = NewId();
            // O plugin leva um tempo para registrar.
            rig.Node.Node = null;
            rig.Save(Dial(id));
            await rig.UntilAsync(() => rig.Look(id)?.Status == "failed", "failed without node");

            rig.Manager.Rotate(id, 4);
            rig.Node.Node = new NodeInstall("node-fake.exe", "24.1.0", 24);
            rig.Manager.Restart(PluginZip.Id);
            var plugin = await rig.AppearedAsync(PluginRig.Context(id, PluginZip.Dial));
            await Task.Delay(200);

            Assert.Empty(plugin.Events("dialRotate"));
        }

        [Fact]
        public async Task Feedback_AtualizaATela_EIgnoraOQueNaoServe()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)?.Dial != null, "screen");

            await plugin.CommandAsync("setFeedback", context, new JsonObject
            {
                ["value"] = "42%",
                ["indicator"] = 42,
                ["title"] = "Volume",
                ["desconhecido"] = "x",
                ["icon"] = "data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>",
            });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "value")?.Text == "42%", "value");
            Assert.Equal(42, Item(hold.Rig, id, "indicator")!.Value);
            Assert.Equal("Volume", Item(hold.Rig, id, "title")!.Text);
            Assert.Equal("Volume", hold.Rig.Look(id)!.Title);
            Assert.DoesNotContain(hold.Rig.Look(id)!.Dial!.Items, i => i.Key == "desconhecido");
            // O SVG com script e recusado: fica o icone da acao.
            Assert.StartsWith("data:image/png", Item(hold.Rig, id, "icon")!.Image);

            await plugin.CommandAsync("setFeedback", context, new JsonObject
            {
                ["value"] = new JsonObject { ["value"] = "alto", ["color"] = "#f00", ["opacity"] = 0.5 },
                ["indicator"] = new JsonObject { ["value"] = 900, ["bar_fill_c"] = "0:blue,1:red" },
                ["icon"] = "data:image/png;base64," + Convert.ToBase64String(PluginZip.Png(600, 300)),
            });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "value")?.Text == "alto", "object feedback");
            Assert.Equal(("#ff0000", 0.5), (Item(hold.Rig, id, "value")!.Color, Item(hold.Rig, id, "value")!.Opacity));
            Assert.Equal(100, Item(hold.Rig, id, "indicator")!.Value);
            Assert.Equal("0:#0000ff,1:#ff0000", Item(hold.Rig, id, "indicator")!.BarFill);
            var icon = Item(hold.Rig, id, "icon")!.Image!;
            var size = IconPackImages.ReadRaster(Convert.FromBase64String(icon.Split(',')[1]))!.Value;
            Assert.Equal((400, 200), (size.width, size.height));

            // setImage depois do feedback do icone vale mais (o que chegou por ultimo).
            await plugin.CommandAsync("setImage", context, new JsonObject { ["image"] = "imgs/odd.svg" });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "icon")?.Image?.StartsWith("data:image/svg") == true,
                "setImage");
            // setTitle cru (plugins antigos) tambem e o titulo; enabled=false esconde um item.
            await plugin.CommandAsync("setTitle", context, new JsonObject { ["title"] = "Mudo" });
            await plugin.CommandAsync("setFeedback", context, new JsonObject
            {
                ["indicator"] = new JsonObject { ["enabled"] = false },
            });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "indicator") == null
                && Item(hold.Rig, id, "title")?.Text == "Mudo", "setTitle and hidden bar");
        }

        [Fact]
        public async Task TrocaDeLayout_ETiposRuinsSaoIgnorados()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)?.Dial != null, "screen");
            string Keys() => string.Join(",", hold.Rig.Look(id)?.Dial?.Items.Select(i => i.Key) ?? Array.Empty<string>());

            foreach (var bad in new[] { "layouts/bad.json", "../manifest.json", "$Z1", "http://example.invalid/a.json" })
                await plugin.CommandAsync("setFeedbackLayout", context, new JsonObject { ["layout"] = bad });
            await plugin.CommandAsync("setFeedbackLayout", context, new JsonObject { ["layout"] = 3 });
            await plugin.CommandAsync("setFeedback", context);
            await plugin.CommandAsync("setFeedback", "outro-contexto", new JsonObject { ["value"] = "x" });
            await plugin.CommandAsync("setFeedback", context, new JsonObject { ["value"] = "depois" });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "value")?.Text == "depois", "still the old layout");
            Assert.Equal("title,icon,value,indicator", Keys());
            Assert.Contains("layout 'layouts/bad.json' refused", hold.Rig.Logs);

            await plugin.CommandAsync("setFeedbackLayout", context,
                new JsonObject { ["layout"] = "layouts/custom.json" });
            await plugin.CommandAsync("setFeedback", context, new JsonObject
            {
                ["picture"] = "imgs/odd.svg",
                ["level"] = -4,
            });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "picture")?.Image != null, "custom layout");
            Assert.Equal("title,picture,level", Keys());
            Assert.Equal((-4d, -10d, 10d), (Item(hold.Rig, id, "level")!.Value, Item(hold.Rig, id, "level")!.Min,
                Item(hold.Rig, id, "level")!.Max));

            // De volta a um embutido: os valores comecam de novo.
            await plugin.CommandAsync("setFeedbackLayout", context, new JsonObject { ["layout"] = "$B1" });
            await hold.Rig.UntilAsync(() => Keys() == "title,icon,value,indicator", "back to $B1");
            Assert.Equal("", Item(hold.Rig, id, "value")!.Text);
        }

        [Fact]
        public async Task TriggerDescription_SubstituiEVoltaAoManifest()
        {
            var (hold, plugin, id, context) = await OneDialAsync();
            await using var _ = hold;
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)?.Dial != null, "screen");

            await plugin.CommandAsync("setTriggerDescription", context,
                new JsonObject { ["touch"] = "Silenciar", ["longTouch"] = new string('x', 300), ["push"] = 5 });
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)!.Dial!.Triggers?.Touch == "Silenciar", "new");
            var triggers = hold.Rig.Look(id)!.Dial!.Triggers!;
            Assert.Null(triggers.Rotate);
            Assert.Null(triggers.Push);
            Assert.Equal(PluginDialTriggers.MaxChars, triggers.LongTouch!.Length);

            await plugin.CommandAsync("setTriggerDescription", context, new JsonObject());
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)!.Dial!.Triggers?.Rotate == "Ajusta", "manifest again");
        }

        [Fact]
        public async Task InundacaoDeFeedback_EnviaPoucasTelas()
        {
            var (hold, plugin, id, context) = await OneDialAsync(o => o with
            {
                LookInterval = TimeSpan.FromMilliseconds(200),
            });
            await using var _ = hold;
            await hold.Rig.UntilAsync(() => hold.Rig.Look(id)?.Dial != null, "screen");
            int Sent() => hold.Rig.Sent.Select(s => s.payload).OfType<PluginLookDelta>().Count(d => d.ButtonId == id);
            var before = Sent();
            var clock = System.Diagnostics.Stopwatch.StartNew();

            for (var i = 1; i <= 150; i++)
                await plugin.CommandAsync("setFeedback", context, new JsonObject { ["indicator"] = i % 101 });
            await plugin.CommandAsync("setFeedback", context, new JsonObject { ["value"] = "fim" });
            await hold.Rig.UntilAsync(() => Item(hold.Rig, id, "value")?.Text == "fim", "the last one");

            Assert.True(Sent() - before <= clock.ElapsedMilliseconds / 200 + 2, "sent " + (Sent() - before));
        }

        [Fact]
        public void ClienteRemoto_NaoCriaNemTrocaOController()
        {
            DeckProfile Profile(params DeckButton[] buttons) => new() { Id = "p", Buttons = buttons.ToList() };
            var dial = Dial("a");
            var key = PluginRig.Button("a", PluginZip.Dial);

            Assert.Equal("a", ActionPolicy.FindRemoteViolation(Profile(dial), Profile(key))?.Id);
            Assert.Equal("a", ActionPolicy.FindRemoteViolation(Profile(key), Profile(dial))?.Id);
            Assert.Equal("a", ActionPolicy.FindRemoteViolation(Profile(dial), Profile())?.Id);
            // Mover e mudar o tamanho continua liberado.
            var moved = Dial("a", row: 0, column: 0);
            moved.ColumnSpan = 4;
            Assert.Null(ActionPolicy.FindRemoteViolation(Profile(moved), Profile(dial)));
        }

        [Fact]
        public void RateGate_RajadaEDepoisOLimite()
        {
            long now = 0;
            var gate = new RateGate(perSecond: 10, burst: 3, clock: () => now);

            Assert.Equal(new[] { true, true, true, false }, Enumerable.Range(0, 4).Select(_ => gate.TryTake()));
            now += 100;
            Assert.True(gate.TryTake());
            Assert.False(gate.TryTake());
        }
    }
}
