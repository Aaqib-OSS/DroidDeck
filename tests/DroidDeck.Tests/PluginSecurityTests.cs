using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DroidDeck.Actions;
using DroidDeck.Auth;
using DroidDeck.Controllers;
using DroidDeck.Lib;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DroidDeck.Tests
{
    public sealed class PluginPackageTests : IDisposable
    {
        private const string Root = "com.example.fake.sdPlugin/";
        private readonly string _dir = Directory.CreateTempSubdirectory("droiddeck-pkg-").FullName;

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); }
            catch (IOException) { }
        }

        private string Extract(byte[] package, PluginPackageLimits? limits = null)
        {
            using var stream = new MemoryStream(package);
            return PluginPackage.Extract(stream, Path.Combine(_dir, "out"), limits ?? new PluginPackageLimits());
        }

        private static Dictionary<string, byte[]> With(string name, byte[]? data = null)
        {
            var files = PluginZip.Files();
            files[name] = data ?? new byte[] { 1 };
            return files;
        }

        [Fact]
        public void PacoteBom_EExtraidoESePodeEscreverNele()
        {
            var folder = Extract(PluginZip.Build(With("__MACOSX/._junk")));

            Assert.Equal("com.example.fake.sdPlugin", Path.GetFileName(folder));
            Assert.Equal("com.example.fake", PluginManifest.Load(folder).Uuid);
            Directory.CreateDirectory(Path.Combine(folder, "logs"));
            File.WriteAllText(Path.Combine(folder, "logs", "a.log"), "x");
            Assert.False(Directory.Exists(Path.Combine(_dir, "out", "__MACOSX")));
        }

        [Theory]
        [InlineData(Root + "../../evil.txt")]
        [InlineData(Root + "..\\..\\evil.txt")]
        [InlineData("../evil.txt")]
        [InlineData("/evil.txt")]
        [InlineData("C:/evil.txt")]
        [InlineData(Root + "C:/evil.txt")]
        [InlineData(Root + "bin/plugin.js:stream")]
        [InlineData(Root + "a./x")]
        [InlineData(Root + "a /x")]
        [InlineData(Root + "nul")]
        [InlineData(Root + "bin/COM1.txt")]
        [InlineData(Root + "a//b")]
        [InlineData(Root + "BIN/PLUGIN.JS")]
        [InlineData(Root + "bin/plugin.js/child")]
        [InlineData("other.sdPlugin/manifest.json")]
        [InlineData("loose.txt")]
        public void CaminhoHostil_RecusaOPacoteInteiro_SemEscreverForaDaPasta(string name)
        {
            Assert.Throws<LocalizedException>(() => Extract(PluginZip.Build(With(name))));

            Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_dir)!, "evil.txt")));
        }

        [Theory]
        [InlineData(unchecked((int)0xA1FF0000))] // link simbolico do Unix
        [InlineData(0x400)]                      // ponto de nova analise do Windows
        public void Link_ERecusado(int attributes)
        {
            var package = PluginZip.Build(With(Root + "link", Encoding.UTF8.GetBytes("C:\\Windows")),
                e => { if (e.FullName.EndsWith("link")) e.ExternalAttributes = attributes; });

            Assert.Throws<LocalizedException>(() => Extract(package));
        }

        [Fact]
        public void SemPastaSdPlugin_OuSemManifest_ERecusado()
        {
            var bare = PluginZip.Files().ToDictionary(f => f.Key[Root.Length..], f => f.Value);
            Assert.Throws<LocalizedException>(() => Extract(PluginZip.Build(bare)));
            var noManifest = PluginZip.Files();
            noManifest.Remove(Root + "manifest.json");
            Assert.Throws<LocalizedException>(() => Extract(PluginZip.Build(noManifest)));
            Assert.Throws<LocalizedException>(() => Extract(Encoding.UTF8.GetBytes("not a zip at all")));
            Assert.Throws<LocalizedException>(() => Extract(Array.Empty<byte>()));
        }

        [Fact]
        public void ZipCriptografado_DizQueEProtegido()
        {
            var package = PluginZip.Build();
            // Liga o bit "criptografado" no primeiro registro do indice.
            for (var i = 0; i + 4 < package.Length; i++)
                if (BitConverter.ToUInt32(package, i) == 0x02014B50)
                {
                    package[i + 8] |= 1;
                    break;
                }

            var error = Assert.ThrowsAny<LocalizedException>(() => Extract(package));

            Assert.Contains("protegido", error.Message);
        }

        [Fact]
        public void Limites_SaoContadosNaLeitura()
        {
            var big = With(Root + "big.bin", new byte[2 * 1024 * 1024]);
            var package = PluginZip.Build(big);

            Assert.Throws<LocalizedException>(() => Extract(package, new PluginPackageLimits { FileBytes = 1024 * 1024 }));
            Directory.Delete(Path.Combine(_dir, "out"), true);
            Assert.Throws<LocalizedException>(() => Extract(package, new PluginPackageLimits { TotalBytes = 1024 * 1024 }));
            Assert.Throws<LocalizedException>(() => Extract(package, new PluginPackageLimits { ArchiveBytes = 100 }));
            Assert.Throws<LocalizedException>(() => Extract(package, new PluginPackageLimits { Entries = 3 }));
        }

        [Theory]
        [InlineData("..")]
        [InlineData("a..b")]
        [InlineData(".hidden")]
        [InlineData("trailing.")]
        [InlineData("com.example/evil")]
        [InlineData("com.example\\\\evil")]
        [InlineData("con")]
        [InlineData("NUL.plugin")]
        [InlineData("com example")]
        public async Task IdQueNaoServeDeNomeDePasta_ERecusado(string id)
        {
            await using var rig = await PluginRig.StartedAsync(install: false);

            await Assert.ThrowsAnyAsync<LocalizedException>(() =>
                rig.InstallAsync(PluginZip.Build(PluginZip.Files(PluginZip.Manifest(id: id)))));

            Assert.Empty(rig.Manager.List());
            Assert.Empty(Directory.GetDirectories(Path.Combine(rig.Root, "Plugins")));
        }

        [Fact]
        public async Task HtmlAntigo_SemTeclaNemDial_ECodigoCifrado_SaoRecusadosComMotivo()
        {
            await using var rig = await PluginRig.StartedAsync(install: false);

            var html = PluginZip.Files(PluginZip.Manifest(codePath: "index.html"));
            html[Root + "index.html"] = Encoding.UTF8.GetBytes("<html>");
            var error = await Assert.ThrowsAnyAsync<LocalizedException>(() => rig.InstallAsync(PluginZip.Build(html)));
            Assert.Contains("HTML", error.Message);

            var dial = PluginZip.Files("""
                { "UUID": "com.example.fake", "CodePath": "bin/plugin.js",
                  "Actions": [ { "UUID": "a", "Controllers": [ "Neo" ] } ] }
                """);
            error = await Assert.ThrowsAnyAsync<LocalizedException>(() => rig.InstallAsync(PluginZip.Build(dial)));
            Assert.Contains("dials", error.Message);

            var encrypted = PluginZip.Files();
            encrypted[Root + "manifest.json"] = new byte[] { 0x45, 0x4C, 0x47, 0, 0xFF, 0xFE, 0x01, 0x80 };
            error = await Assert.ThrowsAnyAsync<LocalizedException>(() => rig.InstallAsync(PluginZip.Build(encrypted)));
            Assert.Contains("protegido", error.Message);

            var scrambled = PluginZip.Files();
            scrambled[Root + "bin/plugin.js"] = new byte[] { 0x45, 0, 0, 7 };
            error = await Assert.ThrowsAnyAsync<LocalizedException>(() => rig.InstallAsync(PluginZip.Build(scrambled)));
            Assert.Contains("protegido", error.Message);

            Assert.Empty(rig.Manager.List());
        }
    }

    public sealed class PluginImageTests : IDisposable
    {
        private readonly string _base = Directory.CreateTempSubdirectory("droiddeck-img-").FullName;
        private string Folder => Path.Combine(_base, "x.sdPlugin");

        public PluginImageTests() => Directory.CreateDirectory(Folder);

        public void Dispose() => Directory.Delete(_base, recursive: true);

        private static string Data(string type, byte[] bytes) => $"data:{type};base64,{Convert.ToBase64String(bytes)}";

        private static byte[] Decode(string uri) => Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);

        private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"72\" height=\"72\">";

        [Fact]
        public void Raster_ETipadoPeloConteudoEReduzido()
        {
            // Diz que e JPEG, mas e PNG de 600x300.
            var result = PluginImages.FromPlugin(Data("image/jpeg", PluginZip.Png(600, 300)), Folder)!;

            Assert.StartsWith("data:image/png;base64,", result);
            Assert.Equal(("png", 144, 72), IconPackImages.ReadRaster(Decode(result)));
            Assert.Equal(("png", 20, 20), IconPackImages.ReadRaster(Decode(
                PluginImages.FromPlugin(Data("image/png", PluginZip.Png(20, 20)), Folder)!)));
        }

        [Fact]
        public void Conteudo_RecusadoQuandoNaoEImagemOuEGrandeDemais()
        {
            var huge = PluginZip.Png(20, 20);
            // Um cabecalho que promete 20000x20000 num arquivo minusculo.
            huge[16] = 0; huge[17] = 0; huge[18] = 0x4E; huge[19] = 0x20;
            huge[20] = 0; huge[21] = 0; huge[22] = 0x4E; huge[23] = 0x20;
            foreach (var bad in new[]
                     {
                         Data("image/png", huge),
                         Data("image/png", Encoding.UTF8.GetBytes("<html><script>1</script></html>")),
                         Data("image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 }),
                         Data("text/html", PluginZip.Png(2, 2)),
                         "data:image/png;base64,@@@",
                         "data:image/png",
                         "https://example.invalid/a.png",
                         Svg + "<script>alert(1)</script></svg>",
                         Svg + "<rect onload=\"x()\"/></svg>",
                         Svg + "<image href=\"https://example.invalid/a.png\"/></svg>",
                         Svg + "<image href=\"file:///c:/secret.png\"/></svg>",
                         Svg + $"<image href=\"{Data("image/png", huge)}\"/></svg>",
                         Svg + "<image href=\"data:image/png;base64,AAAA\"/></svg>",
                         Svg + new string(' ', 300_000) + "</svg>",
                         "<!DOCTYPE svg [<!ENTITY a \"aaaa\">]>" + Svg + "<text>&a;</text></svg>",
                     })
                Assert.Null(PluginImages.FromPlugin(bad, Folder));
        }

        [Fact]
        public void Svg_ELimpoEAceitaImagemPequenaEmbutida()
        {
            var inner = Data("image/png", PluginZip.Png(10, 10));

            foreach (var good in new[]
                     {
                         Svg + $"<image href=\"{inner}\"/></svg>",
                         "data:image/svg+xml;charset=utf8," + Svg + "<rect fill=\"#fff\" width=\"100%\" height=\"5\"/></svg>",
                         "data:image/svg+xml," + Uri.EscapeDataString(Svg + "</svg>"),
                     })
                Assert.StartsWith("data:image/svg+xml;base64,", PluginImages.FromPlugin(good, Folder));
        }

        [Fact]
        public void Caminho_SoDeDentroDaPastaDoPlugin()
        {
            var outside = Path.Combine(_base, "secret.png");
            File.WriteAllBytes(outside, PluginZip.Png(4, 4));
            File.WriteAllBytes(Path.Combine(Folder, "ok.png"), PluginZip.Png(4, 4));
            File.WriteAllText(Path.Combine(Folder, "notes.png"), "token=123");

            Assert.NotNull(PluginImages.FromPlugin(Path.Combine(Folder, "ok.png"), Folder));
            Assert.NotNull(PluginImages.FromManifest("ok", Folder));
            Assert.Null(PluginImages.FromPlugin(outside, Folder));
            Assert.Null(PluginImages.FromPlugin(Folder + "\\..\\secret.png", Folder));
            Assert.Null(PluginImages.FromPlugin(Path.Combine(Folder, "notes.png"), Folder));
            Assert.Null(PluginImages.FromManifest("../secret", Folder));
        }
    }

    public class PluginHostGapTests
    {
        private static JsonObject Command(string name, string context, JsonObject? payload = null)
        {
            var command = new JsonObject { ["event"] = name, ["context"] = context };
            if (payload != null) command["payload"] = payload;
            return command;
        }

        [Theory]
        [InlineData(false, 1)]
        [InlineData(true, 0)]
        public async Task DoisEstados_AlternamAoSoltar_SalvoDisableAutomaticStates(bool disabled, int expected)
        {
            using var plugin = new TempPlugin();
            plugin.Write("manifest.json",
                "{ \"UUID\": \"com.example.fake\", \"CodePath\": \"bin/plugin.js\", \"Actions\": [ { \"UUID\": \"a\", " +
                "\"DisableAutomaticStates\": " + (disabled ? "true" : "false") + ", \"States\": [ {}, {} ] } ] }");
            var launcher = new FakePluginLauncher();
            await using var host = new PluginHost(PluginManifest.Load(plugin.Folder),
                new PluginHostOptions { NodePath = "node-fake.exe" }, launcher);
            await host.StartAsync();
            var context = await host.WillAppearAsync("a", 0, 0, context: "fixed");
            Assert.Equal("fixed", context);

            await host.KeyDownAsync(context);
            Assert.Equal(0, host.GetInstance(context)!.State);
            await host.KeyUpAsync(context);

            Assert.Equal(expected, host.GetInstance(context)!.State);
        }

        [Fact]
        public async Task PedidosNaoImplementados_NaoDeixamOPluginEsperandoNemEnchemOLog()
        {
            await using var session = await FakeSession.RegisteredAsync();
            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 0, 0);
            await session.ReceiveAsync();

            var resources = Command("getResources", context);
            resources["id"] = "r1";
            await session.SendAsync(resources);
            var reply = await session.ReceiveAsync();
            Assert.Equal("didReceiveResources", (string?)reply["event"]);
            Assert.Equal("r1", (string?)reply["id"]);
            Assert.Empty(reply["payload"]!["resources"]!.AsObject());

            for (var i = 0; i < 20; i++)
                foreach (var name in new[] { "setTriggerRotation", "openProfileEditor",
                             "setInfobar", "openPopout", "setPaging" })
                    await session.SendAsync(Command(name, context, new JsonObject()));
            await session.SyncAsync();

            Assert.Equal(5, session.Host.RecentLog.Count(l => l.StartsWith("unsupported command")));
        }

        [Fact]
        public async Task SetSettings_DepoisDoWillDisappear_AindaVale_EGrandeDemaisNao()
        {
            await using var session = await FakeSession.RegisteredAsync(
                new PluginHostOptions { NodePath = "node-fake.exe", MaxSettingsBytes = 100 });
            var saved = new List<(string, string)>();
            session.Host.SettingsChanged += (c, s) => saved.Add((c, s.ToJsonString()));
            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 0, 0);
            await session.Host.WillDisappearAsync(context);
            await session.ReceiveAsync();
            await session.ReceiveAsync();

            await session.SendAsync(Command("setSettings", context, new JsonObject { ["a"] = 1 }));
            await session.SendAsync(Command("setSettings", context, new JsonObject { ["a"] = new string('x', 500) }));
            await session.SendAsync(Command("setTitle", context, new JsonObject { ["title"] = "late" }));
            await session.SendAsync(Command("setSettings", "never-seen", new JsonObject { ["a"] = 2 }));
            await session.SyncAsync();

            Assert.Equal((context, "{\"a\":1}"), Assert.Single(saved));
            Assert.Empty(session.Changes);
        }

        [Fact]
        public async Task TitleParametersDidChange_TemOFormatoDoProtocolo()
        {
            await using var session = await FakeSession.RegisteredAsync();
            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 3, 1);
            await session.ReceiveAsync();

            await session.Host.TitleParametersDidChangeAsync(context, "Do usuario");
            var message = await session.ReceiveAsync();

            Assert.Equal("titleParametersDidChange", (string?)message["event"]);
            Assert.Equal(context, (string?)message["context"]);
            var payload = message["payload"]!.AsObject();
            Assert.Equal("Do usuario", (string?)payload["title"]);
            Assert.False(payload.ContainsKey("isInMultiAction"));
            Assert.Equal(3, (int)payload["coordinates"]!["column"]!);
            var parameters = payload["titleParameters"]!;
            Assert.Equal("bottom", (string?)parameters["titleAlignment"]);
            Assert.True((bool)parameters["showTitle"]!);
            Assert.Equal(12, (int)parameters["fontSize"]!);
        }
    }

    /// <summary>
    /// O TestServer nao tem IP remoto: pela rede, as requisicoes contam como vindas de fora do
    /// PC. O caso local usa o controlador direto, com uma conexao de loopback.
    /// </summary>
    public class PluginEndpointTests : IClassFixture<ServerFactory>
    {
        private readonly WebApplicationFactory<DroidDeck.Program> _factory;

        public PluginEndpointTests(ServerFactory factory) => _factory = factory;

        private HttpClient Client()
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", ApiKeyProvider.GetKey());
            return client;
        }

        [Fact]
        public async Task DeFora_NaoLigaNemInstalaNemDesinstalaNemLeLog()
        {
            var client = Client();

            foreach (var response in new[]
                     {
                         await client.PutAsJsonAsync("/api/plugins/settings", new { enabled = true }),
                         await client.PostAsync("/api/plugins", new ByteArrayContent(PluginZip.Build())),
                         await client.PutAsJsonAsync("/api/plugins/com.example.fake", new { enabled = true }),
                         await client.DeleteAsync("/api/plugins/com.example.fake"),
                         await client.PostAsync("/api/plugins/com.example.fake/restart", null),
                         await client.GetAsync("/api/plugins/com.example.fake/logs"),
                     })
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            var overview = await client.GetFromJsonAsync<JsonObject>("/api/plugins");
            Assert.True((bool)overview!["experimental"]!);
            Assert.False((bool)overview["enabled"]!);
        }

        [Fact]
        public async Task Remoto_NaoExecutaNemCriaBotaoDePlugin()
        {
            var client = Client();
            var action = new { type = "plugin", parameters = new { plugin = "a", action = "b" } };

            var execute = await client.PostAsJsonAsync("/api/StreamDeck/execute", action);
            var save = await client.PostAsJsonAsync("/api/StreamDeck/profiles",
                new { id = "plugin-remote-test", name = "x", buttons = new[] { new { id = "b1", action } } });

            Assert.Equal(HttpStatusCode.Forbidden, execute.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        }

        [Fact]
        public async Task Desligado_OTipoNaoApareceNoEditor_EOEstadoEstaVazio()
        {
            var client = Client();

            var schema = await client.GetFromJsonAsync<List<ActionSchema>>("/api/actions/schema");
            var state = await client.GetFromJsonAsync<JsonObject>("/api/actions/state/plugin");
            var options = await client.GetFromJsonAsync<JsonArray>("/api/plugins/options/plugins");

            Assert.DoesNotContain(schema!, s => s.Type == "plugin");
            Assert.False((bool)state!["enabled"]!);
            Assert.Empty(state["buttons"]!.AsObject());
            Assert.Empty(options!);
        }

        private static PluginsController Controller(PluginRig rig, IPAddress ip, byte[]? body = null)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = ip;
            if (body != null)
            {
                context.Request.Body = new MemoryStream(body);
                context.Request.ContentLength = body.Length;
            }
            return new PluginsController(rig.Manager) { ControllerContext = new ControllerContext { HttpContext = context } };
        }

        [Fact]
        public async Task DoPc_LigaInstalaEListaAsOpcoes()
        {
            await using var rig = await PluginRig.StartedAsync(enable: false, install: false);

            Assert.IsType<OkObjectResult>(await Controller(rig, IPAddress.Loopback)
                .SetFeature(new PluginsController.EnabledRequest { Enabled = true }));
            var installed = Assert.IsType<OkObjectResult>(
                await Controller(rig, IPAddress.IPv6Loopback, PluginZip.Build()).Install());
            var info = Assert.IsType<PluginInfo>(installed.Value);
            Assert.Equal("com.example.fake", info.Id);
            Assert.Equal("node", info.Runtime);
            Assert.Equal(20, info.RequiredNode);
            Assert.IsType<BadRequestObjectResult>(await Controller(rig, IPAddress.Loopback, new byte[] { 1, 2 }).Install());

            var options = Assert.IsType<OkObjectResult>(Controller(rig, IPAddress.Parse("192.168.0.9"))
                .ActionOptions("com.example.fake"));
            var json = System.Text.Json.JsonSerializer.Serialize(options.Value);
            Assert.Contains("com.example.fake.counter", json);
            Assert.DoesNotContain("com.example.fake.dial", json);
            Assert.IsType<OkObjectResult>(Controller(rig, IPAddress.Loopback).Logs("com.example.fake"));
            Assert.IsType<NotFoundResult>(Controller(rig, IPAddress.Loopback).Logs("nope"));
            Assert.Equal(403, Assert.IsType<ObjectResult>(Controller(rig, IPAddress.Parse("192.168.0.9"))
                .Logs("com.example.fake")).StatusCode);

            var schema = new PluginActionProvider(rig.Manager);
            Assert.True(((IActionProvider)schema).Listed);
        }
    }
}
