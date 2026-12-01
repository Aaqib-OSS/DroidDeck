using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DroidDeck.Auth;
using DroidDeck.Controllers;
using DroidDeck.Lib;
using DroidDeck.Models;
using DroidDeck.Plugins;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>
    /// A fronteira do Property Inspector (a tela de configuracao em HTML de um plugin): quem
    /// abre uma sessao, o que ela alcanca e o que acontece quando ela acaba.
    /// </summary>
    internal static class InspectorTest
    {
        public const string EntryHtml = "<!doctype html><title>pi</title><script src=\"pi.js\"></script>";
        public const string PluginSecret = "segredo-fora-da-lista";
        public const string LocaleJson = "﻿// textos\n{\"Name\":\"" + PluginSecret + "\",\"token\":\"" + PluginSecret
            + "\",\"Localization\":{\"Title\":\"Titulo\",\"Menu\":{\"Ok\":\"Certo\",\"n\":1},"
            + "\"lista\":[\"" + PluginSecret + "\"],\"ligado\":true,},}";

        public static byte[] Package(string id = PluginZip.Id, string version = "1.0.0.0", string? inspector = null)
        {
            var manifest = PluginZip.Manifest(id, version);
            if (inspector != null) manifest = manifest.Replace("ui/pi.html", inspector);
            var root = id + ".sdPlugin/";
            var files = PluginZip.Files(manifest).ToDictionary(
                f => root + f.Key[(f.Key.IndexOf('/') + 1)..], f => f.Value);
            void Add(string name, string text) => files[root + name] = Encoding.UTF8.GetBytes(text);
            Add("ui/pi.html", EntryHtml);
            Add("ui/pi.js", "window.connectElgatoStreamDeckSocket = function () {};");
            Add("ui/pi.css", "body{}");
            Add("ui/data.json", PluginSecret);
            Add("en.json", LocaleJson);
            // Nome de idioma sem o formato de idioma: como um cache gravado em execucao.
            Add("de.json", "{\"token\":\"" + PluginSecret + "\"}");
            Add("pt.json", "{\"Localization\":{\"a\":\"" + PluginSecret + "\"}}");
            Add("ui/en.json", "{\"Localization\":{\"a\":\"" + PluginSecret + "\"}}");
            Add("logs/en.json", "{\"Localization\":{\"a\":\"" + PluginSecret + "\"}}");
            Add("ui/tokens.env", PluginSecret);
            Add("ui/.env", PluginSecret);
            Add("ui/notes.log", PluginSecret);
            Add("ui/longstylesheetname.cssbackup", PluginSecret);
            Add("logs/com.example.fake.0.log", PluginSecret);
            Add("logs/dump.js", PluginSecret);
            return PluginZip.Build(files);
        }

        public static async Task<PluginRig> RigAsync(PluginInspectorLimits? limits = null)
        {
            var rig = new PluginRig();
            if (limits != null) rig.Options = rig.Options with { Inspector = limits };
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            await rig.InstallAsync(Package());
            return rig;
        }

        public static Task<PluginInspectorOpened> OpenAsync(this PluginRig rig, string button = "b1", string slot = "tap",
            string action = PluginZip.Counter, string plugin = PluginZip.Id) =>
            rig.Manager.OpenInspectorAsync(button, slot, plugin, action, 4787);

        public static string Secret(this PluginInspectorOpened opened) =>
            Regex.Match(opened.Url, "/pi/([0-9A-F]+)/").Groups[1].Value;

        public static int Port(this PluginInspectorOpened opened) => new Uri(opened.Url).Port;

        /// <summary>
        /// Um pedido HTTP escrito a mao: o HttpClient resolveria os ".." antes de mandar.
        /// </summary>
        public static async Task<(int status, Dictionary<string, string> headers, string body)> RawAsync(
            int port, string target, string? host = null, string method = "GET", string extra = "")
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            await using var stream = client.GetStream();
            var request = $"{method} {target} HTTP/1.1\r\nHost: {host ?? "127.0.0.1:" + port}\r\n{extra}Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(request));
            using var ms = new MemoryStream();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await stream.CopyToAsync(ms, timeout.Token);
            var text = Encoding.UTF8.GetString(ms.ToArray());
            var split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var lines = text[..split].Split("\r\n");
            var headers = lines.Skip(1).Select(l => l.Split(':', 2))
                .ToDictionary(p => p[0], p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
            return (int.Parse(lines[0].Split(' ')[1]), headers, text[(split + 4)..]);
        }

        public static Task<(int status, Dictionary<string, string> headers, string body)> GetAsync(
            PluginInspectorOpened opened, string relative) =>
            RawAsync(opened.Port(), $"/pi/{opened.Secret()}/{relative}");
    }

    /// <summary>A pagina do plugin vista pelo servidor: um WebSocket com Origin "null".</summary>
    internal sealed class FakeInspector : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<JsonObject> Received { get; } = new();
        public Task Closed => _closed.Task;

        public static async Task<FakeInspector> ConnectAsync(int port, string? origin = "null", string path = "/")
        {
            var inspector = new FakeInspector();
            if (origin != null) inspector._socket.Options.SetRequestHeader("Origin", origin);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await inspector._socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}{path}"), timeout.Token);
            _ = Task.Run(inspector.ReadAsync);
            return inspector;
        }

        /// <summary>Conecta e se registra como a pagina da sessao.</summary>
        public static async Task<FakeInspector> OpenAsync(PluginInspectorOpened opened)
        {
            var inspector = await ConnectAsync(opened.Port());
            await inspector.RegisterAsync(opened.Secret());
            return inspector;
        }

        public Task RegisterAsync(string uuid, string name = PluginInspectorServer.RegisterEvent) =>
            SendAsync(new JsonObject { ["event"] = name, ["uuid"] = uuid });

        public Task SendAsync(JsonNode message) => SendTextAsync(message.ToJsonString());

        public async Task SendTextAsync(string text)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, timeout.Token);
        }

        public Task CommandAsync(string name, JsonNode? payload = null, string? context = null,
            string? action = null, string? id = null)
        {
            var message = new JsonObject { ["event"] = name };
            if (context != null) message["context"] = context;
            if (action != null) message["action"] = action;
            if (payload != null) message["payload"] = payload;
            if (id != null) message["id"] = id;
            return SendAsync(message);
        }

        public JsonObject? Last(string name) => Received.LastOrDefault(m => (string?)m["event"] == name);
        public int Count(string name) => Received.Count(m => (string?)m["event"] == name);

        private async Task ReadAsync()
        {
            try
            {
                var buffer = new byte[64 * 1024];
                using var message = new MemoryStream();
                while (_socket.State == WebSocketState.Open)
                {
                    var result = await _socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;
                    Received.Enqueue(JsonNode.Parse(Encoding.UTF8.GetString(message.ToArray()))!.AsObject());
                    message.SetLength(0);
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException
                                          or OperationCanceledException or InvalidOperationException)
            {
            }
            finally { _closed.TrySetResult(); }
        }

        public async Task WaitClosedAsync()
        {
            Assert.True(await Task.WhenAny(Closed, Task.Delay(10_000)) == Closed, "the socket stayed open");
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token);
                    await Task.WhenAny(Closed, Task.Delay(2000));
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException) { }
            _socket.Dispose();
        }
    }

    public class PluginInspectorSessionTests
    {
        [Fact]
        public async Task SoAbreParaOBotaoSalvo_ComPortaESegredoProprios()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));

            var opened = await rig.OpenAsync();

            Assert.StartsWith("http://127.0.0.1:", opened.Url);
            Assert.EndsWith("/ui/pi.html", opened.Url);
            Assert.NotEqual(PairingInfo.Port, opened.Port());
            Assert.Equal(64, opened.Secret().Length); // 256 bits
            Assert.DoesNotContain(opened.Id, opened.Url);
            var again = await rig.OpenAsync();
            Assert.NotEqual(opened.Secret(), again.Secret());
            // Reabrir o mesmo botao encerra a anterior.
            Assert.False(rig.Manager.InspectorIsOpen(opened.Id));
            Assert.Equal(1, rig.Manager.Inspectors.Count);

            foreach (var refused in new Func<Task>[]
                     {
                         () => rig.OpenAsync("nao-existe"),
                         () => rig.OpenAsync(slot: "longPress"),
                         () => rig.OpenAsync(slot: "active"),
                         () => rig.OpenAsync(action: PluginZip.Toggle),
                         () => rig.OpenAsync(plugin: "com.example.outro"),
                     })
                Assert.Equal(404, (await Assert.ThrowsAsync<PluginInspectorException>(refused)).Status);
        }

        [Fact]
        public async Task PluginDesativadoOuRecursoDesligado_NaoAbre_ENadaFicaEscutando()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            Assert.Equal(0, rig.Manager.Inspectors.Port); // so sobe quando alguem abre

            await rig.Manager.SetPluginEnabledAsync(PluginZip.Id, false);
            Assert.Equal(400, (await Assert.ThrowsAsync<PluginInspectorException>(() => rig.OpenAsync())).Status);

            await rig.Manager.SetEnabledAsync(false);
            await Assert.ThrowsAsync<PluginInspectorException>(() => rig.OpenAsync());
            Assert.Equal(0, rig.Manager.Inspectors.Port);
        }

        [Theory]
        [InlineData("../../plugins.json")]
        [InlineData("ui/../../outro.html")]
        [InlineData("C:/Windows/win.ini")]
        [InlineData("ui/data.json")]
        [InlineData("ui/nao-existe.html")]
        [InlineData("logs/com.example.fake.0.log")]
        public async Task PaginaDeEntradaDoManifestForaDasRegras_NaoAbre(string declared)
        {
            await using var rig = await InspectorTest.RigAsync();
            await rig.InstallAsync(InspectorTest.Package(version: "2.0.0.0", inspector: declared));
            rig.Save(PluginRig.Button("b1"));

            var error = await Assert.ThrowsAsync<PluginInspectorException>(() => rig.OpenAsync());

            Assert.Equal(400, error.Status);
        }

        [Fact]
        public async Task LimiteDeSessoes()
        {
            await using var rig = await InspectorTest.RigAsync(new PluginInspectorLimits { MaxSessions = 2 });
            rig.Save(PluginRig.Button("b1"), PluginRig.Button("b2", column: 1), PluginRig.Button("b3", column: 2));

            var first = await rig.OpenAsync("b1");
            await rig.OpenAsync("b2");

            Assert.Equal(429, (await Assert.ThrowsAsync<PluginInspectorException>(() => rig.OpenAsync("b3"))).Status);
            Assert.True(rig.Manager.CloseInspector(first.Id));
            Assert.False(rig.Manager.CloseInspector(first.Id));
            await rig.OpenAsync("b3");
        }

        [Fact]
        public async Task SemNinguemConectar_ASessaoVence_MasComConexaoNao()
        {
            await using var rig = await InspectorTest.RigAsync(
                new PluginInspectorLimits { ConnectTimeout = TimeSpan.FromSeconds(3) });
            rig.Save(PluginRig.Button("b1"), PluginRig.Button("b2", column: 1));
            var idle = await rig.OpenAsync("b1");
            var used = await rig.OpenAsync("b2");
            await using var inspector = await FakeInspector.OpenAsync(used);

            await rig.UntilAsync(() => !rig.Manager.InspectorIsOpen(idle.Id), "the expiry");
            await Task.Delay(900);

            Assert.True(rig.Manager.InspectorIsOpen(used.Id));
            Assert.Equal(404, (await InspectorTest.GetAsync(idle, "ui/pi.html")).status);
        }

        [Theory]
        [InlineData("disable")]
        [InlineData("update")]
        [InlineData("uninstall")]
        [InlineData("restart")]
        [InlineData("feature")]
        [InlineData("button-removed")]
        [InlineData("button-changed")]
        [InlineData("button-other-plugin")]
        [InlineData("crash")]
        [InlineData("close")]
        public async Task ASessaoAcaba(string how)
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            await rig.AppearedAsync(PluginRig.Context("b1"));
            var opened = await rig.OpenAsync();
            await using var inspector = await FakeInspector.OpenAsync(opened);
            await rig.UntilAsync(() => rig.Launcher.Current.Events("propertyInspectorDidAppear").Count == 1, "appear");
            var port = opened.Port();
            Assert.Equal(200, (await InspectorTest.GetAsync(opened, "ui/pi.html")).status);

            switch (how)
            {
                case "disable": await rig.Manager.SetPluginEnabledAsync(PluginZip.Id, false); break;
                case "update": await rig.InstallAsync(InspectorTest.Package(version: "2.0.0.0")); break;
                case "uninstall": await rig.Manager.UninstallAsync(PluginZip.Id); break;
                case "restart": rig.Manager.Restart(PluginZip.Id); break;
                case "feature": await rig.Manager.SetEnabledAsync(false); break;
                case "button-removed": rig.Save(); break;
                case "button-changed": rig.Save(PluginRig.Button("b1", PluginZip.Toggle)); break;
                case "button-other-plugin":
                    rig.Save(new DeckButton { Id = "b1", Action = PluginRig.Action(PluginZip.Counter, "com.example.outro") });
                    break;
                case "crash": rig.Launcher.Current.Crash(); break;
                case "close": rig.Manager.CloseInspector(opened.Id); break;
            }

            await inspector.WaitClosedAsync();
            await rig.UntilAsync(() => !rig.Manager.InspectorIsOpen(opened.Id), "the session to end");
            // O segredo deixa de valer, nos arquivos e no WebSocket.
            if (how != "feature")
                Assert.Equal(404, (await InspectorTest.RawAsync(port, $"/pi/{opened.Secret()}/ui/pi.html")).status);
            else
                await Assert.ThrowsAnyAsync<SocketException>(() => InspectorTest.RawAsync(port, "/"));
        }

        [Fact]
        public async Task ToggleDesligado_FechaATelaDaAcaoDoEstadoLigado()
        {
            await using var rig = await InspectorTest.RigAsync();
            var button = PluginRig.Button("b1");
            button.Toggle = true;
            button.ActiveAction = PluginRig.Action(PluginZip.Counter);
            rig.Save(button);
            var opened = await rig.OpenAsync(slot: "active");

            var plain = PluginRig.Button("b1");
            plain.ActiveAction = PluginRig.Action(PluginZip.Counter);
            rig.Save(plain);

            await rig.UntilAsync(() => !rig.Manager.InspectorIsOpen(opened.Id), "the session to end");
        }
    }

    public class PluginInspectorHttpTests
    {
        [Fact]
        public async Task Arquivos_ComOsCabecalhosEOScriptDaConexao()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            var secret = opened.Secret();

            var (status, headers, body) = await InspectorTest.GetAsync(opened, "ui/pi.html?x=1");

            Assert.Equal(200, status);
            // O de compatibilidade vem antes de qualquer script da pagina, depois do doctype.
            Assert.StartsWith($"<!doctype html><script src=\"/pi/{secret}/~droiddeck/shim.js\"></script>"
                + "<title>pi</title><script src=\"pi.js\"></script>", body);
            Assert.Contains($"<script src=\"/pi/{secret}/~droiddeck/bootstrap.js\"></script>", body);
            Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
            Assert.Equal("no-referrer", headers["Referrer-Policy"]);
            Assert.Equal("no-store", headers["Cache-Control"]);
            Assert.False(headers.ContainsKey("Server"));
            var csp = headers["Content-Security-Policy"].Split("; ");
            Assert.Contains("sandbox allow-scripts allow-forms", csp);
            Assert.Contains("default-src 'none'", csp);
            Assert.Contains("form-action 'none'", csp);
            Assert.Contains("object-src 'none'", csp);
            // So o WebSocket e a pasta desta sessao: nem o resto do servidor, nem outra porta.
            Assert.Contains($"connect-src ws://127.0.0.1:{opened.Port()} "
                + $"http://127.0.0.1:{opened.Port()}/pi/{secret}/", csp);
            // "ws://localhost" e resolvido no script de compatibilidade, nunca liberado aqui.
            Assert.DoesNotContain("localhost:" + opened.Port(), headers["Content-Security-Policy"]);
            Assert.Contains("frame-ancestors http://localhost:4787 http://127.0.0.1:4787", csp);
            Assert.Contains($"script-src http://127.0.0.1:{opened.Port()}/pi/{secret}/ 'unsafe-inline'", csp);
            Assert.DoesNotContain("allow-same-origin", headers["Content-Security-Policy"]);
            Assert.DoesNotContain("https:", headers["Content-Security-Policy"]);

            foreach (var (file, type) in new[]
                     {
                         ("ui/pi.js", "text/javascript"), ("ui/pi.css", "text/css"), ("UI/PI.CSS", "text/css"),
                         ("imgs/odd.svg", "image/svg+xml"), ("imgs/even.png", "image/png"),
                     })
            {
                var response = await InspectorTest.GetAsync(opened, file);
                Assert.True(response.status == 200, file);
                Assert.StartsWith(type, response.headers["Content-Type"]);
                // Um SVG aberto direto tambem fica em sandbox.
                Assert.Contains("sandbox allow-scripts allow-forms", response.headers["Content-Security-Policy"]);
                Assert.Equal("nosniff", response.headers["X-Content-Type-Options"]);
            }

            var bootstrap = await InspectorTest.GetAsync(opened, "~droiddeck/bootstrap.js");
            Assert.Equal(200, bootstrap.status);
            Assert.Contains(secret, bootstrap.body);
            Assert.Contains("registerPropertyInspector", bootstrap.body);
            Assert.Contains("connectElgatoStreamDeckSocket", bootstrap.body);
            Assert.DoesNotContain(ApiKeyProvider.GetKey(), bootstrap.body);
            Assert.DoesNotContain(rig.Root.Replace("\\", "\\\\"), bootstrap.body);
        }

        [Fact]
        public async Task BootstrapEscapaOQueVemDasConfiguracoes()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            rig.Manager.Store(PluginZip.Id).SetSettings(PluginRig.Context("b1"),
                new JsonObject { ["x"] = "</script><script>alert(1)</script>\u2028\"');//" });

            var bootstrap = await InspectorTest.GetAsync(opened, "~droiddeck/bootstrap.js");

            Assert.DoesNotContain("</script>", bootstrap.body);
            Assert.DoesNotContain("\u2028", bootstrap.body);
            Assert.DoesNotContain("');//", bootstrap.body);
        }

        [Theory]
        [InlineData("../manifest.json")]
        [InlineData("ui/../ui/pi.html")]
        [InlineData("ui/./pi.html")]
        [InlineData("%2e%2e/ui/pi.html")]
        [InlineData("ui/%2e%2e/ui/pi.html")]
        [InlineData("ui%2fpi.html")]
        [InlineData("ui%2Fpi.html")]
        [InlineData("ui%5cpi.html")]
        [InlineData("ui\\pi.html")]
        [InlineData("..%5c..%5cplugins.json")]
        [InlineData("%252e%252e/ui/pi.html")]
        [InlineData("ui/pi.html%00.png")]
        [InlineData("ui//pi.html")]
        [InlineData("/ui/pi.html")]
        [InlineData("C:/Windows/win.ini")]
        [InlineData("C%3A/Windows/System32/drivers/etc/hosts")]
        [InlineData("ui/pi.html::$DATA")]
        [InlineData("ui/pi.html%3A%3A%24DATA")]
        [InlineData("ui/pi.html:stream.js")]
        [InlineData("ui/pi.html.")]
        [InlineData("ui/pi.html%20")]
        [InlineData("ui./pi.html")]
        [InlineData("CON")]
        [InlineData("ui/NUL.js")]
        [InlineData("ui/com1.html")]
        [InlineData("ui/*.html")]
        [InlineData("ui")]
        [InlineData("ui/")]
        [InlineData("")]
        [InlineData("manifest.json")]
        [InlineData("ui/data.json")]
        [InlineData("ui/en.json")]
        [InlineData("logs/en.json")]
        [InlineData("de.json")]
        [InlineData("pt.json")]
        [InlineData("fr.json")]
        [InlineData("ui/../en.json")]
        [InlineData("ui%2f..%2fen.json")]
        [InlineData("en.json::$DATA")]
        [InlineData("en.json.")]
        [InlineData("~droiddeck/en.json")]
        [InlineData("~droiddeck/shim.js.map")]
        [InlineData("ui/tokens.env")]
        [InlineData("ui/.env")]
        [InlineData("ui/notes.log")]
        [InlineData("logs/com.example.fake.0.log")]
        [InlineData("logs/dump.js")]
        [InlineData("LOGS/dump.js")]
        [InlineData("ui/longstylesheetname.cssbackup")]
        [InlineData("ui/LONGST~1.CSS")]
        public async Task CaminhoHostil_NaoEntregaNada(string path)
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();

            var response = await InspectorTest.GetAsync(opened, path);

            Assert.NotEqual(200, response.status);
            Assert.DoesNotContain(InspectorTest.PluginSecret, response.body);
            Assert.DoesNotContain("<title>pi</title>", response.body);
        }

        [Fact]
        public async Task TextosTraduzidos_SoOObjetoLocalizationDaRaiz()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();

            foreach (var name in new[] { "en.json", "EN.JSON" })
            {
                var (status, headers, body) = await InspectorTest.GetAsync(opened, name);

                Assert.Equal(200, status);
                Assert.StartsWith("application/json", headers["Content-Type"]);
                Assert.Equal("null", headers["Access-Control-Allow-Origin"]);
                Assert.Contains("sandbox allow-scripts allow-forms", headers["Content-Security-Policy"]);
                Assert.Equal("{\"Localization\":{\"Title\":\"Titulo\",\"Menu\":{\"Ok\":\"Certo\"}}}", body);
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("nao e json")]
        [InlineData("[{\"Localization\":{\"a\":\"segredo-fora-da-lista\"}}]")]
        [InlineData("{\"localization\":{\"a\":\"segredo-fora-da-lista\"}}")]
        [InlineData("{\"Localization\":\"segredo-fora-da-lista\"}")]
        [InlineData("{\"x\":{\"Localization\":{\"a\":\"segredo-fora-da-lista\"}}}")]
        [InlineData("grande")]
        [InlineData("fundo")]
        public async Task ArquivoDeIdiomaForaDoFormato_NaoEntregaNada(string content)
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            if (content == "grande")
                content = "{\"Localization\":{\"a\":\"" + InspectorTest.PluginSecret + new string('a', 1100 * 1024) + "\"}}";
            if (content == "fundo")
                content = "{\"Localization\":" + string.Concat(Enumerable.Repeat("{\"a\":", 5000)) + "1"
                    + new string('}', 5001);
            // Como o plugin gravando por cima enquanto roda.
            File.WriteAllText(Path.Combine(rig.Root, "Plugins", PluginZip.Id + ".sdPlugin", "en.json"), content);

            var response = await InspectorTest.GetAsync(opened, "en.json");

            Assert.Equal(404, response.status);
            Assert.DoesNotContain(InspectorTest.PluginSecret, response.body);
        }

        [Fact]
        public async Task ChavesRepetidasNoIdioma_NaoDerrubamOServidor()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            File.WriteAllText(Path.Combine(rig.Root, "Plugins", PluginZip.Id + ".sdPlugin", "en.json"),
                "{\"Localization\":{\"a\":\"1\",\"a\":\"2\"}}");

            var response = await InspectorTest.GetAsync(opened, "en.json");

            Assert.Equal(200, response.status);
            Assert.Equal("{\"Localization\":{\"a\":\"2\"}}", response.body);
        }

        [Fact]
        public async Task ScriptDeCompatibilidade_EFixo_ESoComASessao()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();

            var shim = await InspectorTest.GetAsync(opened, "~droiddeck/shim.js");

            Assert.Equal(200, shim.status);
            Assert.StartsWith("text/javascript", shim.headers["Content-Type"]);
            Assert.Equal(PluginInspectorShim.Script, shim.body);
            Assert.DoesNotContain(opened.Secret(), shim.body);
            Assert.DoesNotContain("postMessage", shim.body);
            Assert.Contains(PluginInspectorServer.RegisterEvent, shim.body);
            var wrong = new string('0', 64);
            Assert.Equal(404, (await InspectorTest.RawAsync(opened.Port(), $"/pi/{wrong}/~droiddeck/shim.js")).status);
        }

        [Theory]
        [InlineData("<!doctype html><p>", "<!doctype html>|<p>")]
        [InlineData("﻿  <!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01//EN\">\n<html>",
            "﻿  <!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01//EN\">|\n<html>")]
        [InlineData("<?xml version=\"1.0\"?>\n<!-- a -->\n<!-- <script> -->\n<!doctype html><p>",
            "<?xml version=\"1.0\"?>\n<!-- a -->\n<!-- <script> -->\n<!doctype html>|<p>")]
        [InlineData("<html><head><script>a()</script>", "|<html><head><script>a()</script>")]
        [InlineData("<script>var d = \"<!doctype html>\";</script>", "|<script>var d = \"<!doctype html>\";</script>")]
        [InlineData("<!-- <!doctype html> --><p>", "|<!-- <!doctype html> --><p>")]
        [InlineData("<!-- sem fim <!doctype html><p>", "|<!-- sem fim <!doctype html><p>")]
        [InlineData("", "|")]
        public void ScriptDeCompatibilidade_EntraAntesDosScriptsDaPagina(string html, string expected)
        {
            Assert.Equal(expected, PluginInspectorShim.InsertFirst(html, "|"));
        }

        private const string Cdn = "https://sdpi-components.dev/releases/v3/sdpi-components.js";

        [Theory]
        [InlineData("<script src=\"" + Cdn + "\"></script>", "<script src=\"|\"></script>")]
        [InlineData("<SCRIPT defer SRC = '" + Cdn + "'>", "<SCRIPT defer SRC = '|'>")]
        [InlineData("<script\n  src=\"https://sdpi-components.dev/releases/v4/sdpi-components.js\">",
            "<script\n  src=\"|\">")]
        [InlineData("<script src=\"//sdpi-components.dev/releases/v3/sdpi-components.js\">",
            "<script src=\"|\">")]
        public void SdpiDoSiteDela_ViraACopiaDoDroidDeck(string html, string expected)
        {
            Assert.Equal(expected, PluginInspectorLibraries.UseLocalCopies(html, "|"));
        }

        // Nada alem daquele arquivo, daquele site e daquelas series, no src de um script.
        [Theory]
        [InlineData("<script src=\"https://sdpi-components.dev/releases/v2/sdpi-components.js\">")]
        [InlineData("<script src=\"https://sdpi-components.dev/releases/v3/outra.js\">")]
        [InlineData("<script src=\"https://sdpi-components.dev.example.invalid/releases/v3/sdpi-components.js\">")]
        [InlineData("<script src=\"https://example.invalid/releases/v3/sdpi-components.js\">")]
        [InlineData("<script src=\"" + Cdn + "?x=1\">")]
        [InlineData("<script data-src=\"" + Cdn + "\">")]
        [InlineData("<script></script><img src=\"" + Cdn + "\">")]
        [InlineData("<a href=\"" + Cdn + "\">doc</a>")]
        [InlineData("<script src=\"sdpi-components.js\">")]
        public void OutrosEnderecos_FicamComoEstao(string html)
        {
            Assert.Equal(html, PluginInspectorLibraries.UseLocalCopies(html, "|"));
        }

        [Fact]
        public async Task PaginaComSdpiDoSite_RecebeACopiaSemMudarAPolitica()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            File.WriteAllText(Path.Combine(rig.Root, "Plugins", PluginZip.Id + ".sdPlugin", "ui", "pi.html"),
                "<!doctype html><script src=\"" + Cdn + "\"></script>");
            var opened = await rig.OpenAsync();
            var local = $"/pi/{opened.Secret()}/{PluginInspectorLibraries.SdpiPath}";

            var page = await InspectorTest.GetAsync(opened, "ui/pi.html");
            Assert.Contains($"<script src=\"{local}\"></script>", page.body);
            Assert.DoesNotContain("sdpi-components.dev", page.body);
            Assert.DoesNotContain("https:", page.headers["Content-Security-Policy"]);

            var library = await InspectorTest.GetAsync(opened, PluginInspectorLibraries.SdpiPath);
            Assert.Equal(200, library.status);
            Assert.StartsWith("text/javascript", library.headers["Content-Type"]);
            Assert.Contains("sdpi-components v4.0.1", library.body);

            // Sem o segredo de uma sessao, nada.
            var stranger = await InspectorTest.RawAsync(opened.Port(),
                $"/pi/{new string('0', 64)}/{PluginInspectorLibraries.SdpiPath}");
            Assert.Equal(404, stranger.status);
        }

        [Fact]
        public void LicencasDaBibliotecaEmbutida_VaoJuntoNoPrograma()
        {
            var notices = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt"));

            Assert.Contains("sdpi-components 4.0.1", notices);
            Assert.Contains("Corsair Memory", notices);
            Assert.Contains("BSD 3-Clause", notices);
            Assert.Contains("sdpi-components v4.0.1", Encoding.UTF8.GetString(PluginInspectorLibraries.Sdpi));
        }

        [Fact]
        public void HtmlHostilAntesDoDoctype_NaoTravaOServidor()
        {
            var clock = Stopwatch.StartNew();
            foreach (var piece in new[] { "<!---->", "<!-- a --> ", "<!--", "<?a>", " \n" })
                PluginInspectorShim.InsertFirst(string.Concat(Enumerable.Repeat(piece, 20_000)) + "<p>", "|");

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), clock.Elapsed.ToString());
        }

        [Fact]
        public async Task JuncaoParaForaDaPasta_NaoEntregaNada()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            var outside = Directory.CreateDirectory(Path.Combine(rig.Root, "fora")).FullName;
            File.WriteAllText(Path.Combine(outside, "segredo.js"), InspectorTest.PluginSecret);
            var link = Path.Combine(rig.Root, "Plugins", PluginZip.Id + ".sdPlugin", "ui", "link");
            // Juncao nao precisa de privilegio.
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
                       { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
                mklink.WaitForExit();
            Assert.True(File.Exists(Path.Combine(link, "segredo.js")), "the junction was not created");

            try
            {
                var response = await InspectorTest.GetAsync(opened, "ui/link/segredo.js");

                Assert.Equal(404, response.status);
                Assert.DoesNotContain(InspectorTest.PluginSecret, response.body);
            }
            finally { Directory.Delete(link); }
        }

        [Fact]
        public async Task SegredoErrado_OutroMetodo_EAlvoAbsoluto_NaoEntregamNada()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            var (port, secret) = (opened.Port(), opened.Secret());
            var wrong = new string(secret[0] == 'A' ? 'B' : 'A', 1) + secret[1..];

            foreach (var target in new[]
                     {
                         $"/pi/{wrong}/ui/pi.html", $"/pi/{secret[..32]}/ui/pi.html", $"/pi/{opened.Id}/ui/pi.html",
                         $"/pi/{secret.ToLowerInvariant()}/ui/pi.html", $"/pi//ui/pi.html", "/ui/pi.html", "/",
                         "/api/pairing/local-key",
                     })
                Assert.True((await InspectorTest.RawAsync(port, target)).status is 404 or 400, target);

            Assert.Equal(404, (await InspectorTest.RawAsync(port, $"/pi/{secret}/ui/pi.html", method: "POST",
                extra: "Content-Length: 0\r\n")).status);
            var head = await InspectorTest.RawAsync(port, $"/pi/{secret}/ui/pi.html", method: "HEAD");
            Assert.Equal(200, head.status);
            Assert.Empty(head.body);
            var missing = await InspectorTest.RawAsync(port, "/nada");
            Assert.Contains("sandbox", missing.headers["Content-Security-Policy"]);
            Assert.Equal("nosniff", missing.headers["X-Content-Type-Options"]);
        }

        [Fact]
        public async Task HostQueNaoEONosso_ERecusado()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            var (port, target) = (opened.Port(), $"/pi/{opened.Secret()}/ui/pi.html");

            foreach (var host in new[]
                     {
                         $"evil.example:{port}", $"localhost:{port}", $"127.0.0.1.evil.example:{port}",
                         $"localhost.evil.example:{port}", $"evil.localhost:{port}", $"localhost.:{port}",
                         $"127.0.0.1:{port}.evil.example", $"127.0.0.1:{port}@evil.example",
                         "127.0.0.1", $"127.0.0.1:{port + 1}", $"[::1]:{port}", $"127.1:{port}", "",
                     })
            {
                var response = await InspectorTest.RawAsync(port, target, host);
                Assert.True(response.status is 403 or 400, host + " " + response.status);
                Assert.DoesNotContain("<title>pi</title>", response.body);
            }

            // O mesmo vale para o WebSocket.
            var upgrade = "Upgrade: websocket\r\nSec-WebSocket-Version: 13\r\n"
                + "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nOrigin: null\r\nConnection: Upgrade\r\n";
            foreach (var host in new[] { $"evil.example:{port}", $"localhost.evil.example:{port}", $"localhost:{port}" })
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                await using var stream = client.GetStream();
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\n{upgrade}\r\n"));
                var buffer = new byte[64];
                var read = await stream.ReadAsync(buffer);
                Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buffer, 0, read));
            }
        }

        [Fact]
        public async Task SoEscutaNoLoopback()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();

            var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners().Where(e => e.Port == opened.Port()).ToList();

            var listener = Assert.Single(listeners);
            Assert.Equal(IPAddress.Loopback, listener.Address);
        }
    }

    public class PluginInspectorSocketTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("http://localhost:4787")]
        [InlineData("http://127.0.0.1:4787")]
        [InlineData("https://evil.example")]
        [InlineData("file://")]
        public async Task OrigemQueNaoEOpaca_NemConecta(string? origin)
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();

            await Assert.ThrowsAsync<WebSocketException>(() => FakeInspector.ConnectAsync(opened.Port(), origin));
            await Assert.ThrowsAsync<WebSocketException>(() => FakeInspector.ConnectAsync(opened.Port(),
                $"http://127.0.0.1:{opened.Port()}"));
            await Assert.ThrowsAsync<WebSocketException>(() =>
                FakeInspector.ConnectAsync(opened.Port(), path: "/pi/" + opened.Secret()));
        }

        [Fact]
        public async Task SegredoErradoOuReusado_ERecusado_SemDerrubarASessao()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();

            foreach (var (uuid, name) in new[]
                     {
                         (new string('0', 64), PluginInspectorServer.RegisterEvent),
                         (opened.Id, PluginInspectorServer.RegisterEvent),
                         ("", PluginInspectorServer.RegisterEvent),
                         (opened.Secret(), "registerPlugin"),
                     })
            {
                await using var bad = await FakeInspector.ConnectAsync(opened.Port());
                await bad.RegisterAsync(uuid, name);
                await bad.WaitClosedAsync();
                Assert.True(rig.Manager.InspectorIsOpen(opened.Id));
            }
            await using (var notJson = await FakeInspector.ConnectAsync(opened.Port()))
            {
                await notJson.SendTextAsync("[1,");
                await notJson.WaitClosedAsync();
            }

            var good = await FakeInspector.OpenAsync(opened);
            await good.CommandAsync("getSettings", id: "1");
            await rig.UntilAsync(() => good.Count("didReceiveSettings") == 1, "the first connection");

            await using var second = await FakeInspector.ConnectAsync(opened.Port());
            await second.RegisterAsync(opened.Secret());
            await second.WaitClosedAsync();
            await good.CommandAsync("getSettings", id: "2");
            await rig.UntilAsync(() => good.Count("didReceiveSettings") == 2, "the first connection still works");
            Assert.Empty(second.Received);

            // A conexao acabou: o segredo nao serve para outra.
            await good.DisposeAsync();
            await rig.UntilAsync(() => !rig.Manager.InspectorIsOpen(opened.Id), "the end with the socket");
            Assert.Equal(404, (await InspectorTest.GetAsync(opened, "ui/pi.html")).status);
            await Assert.ThrowsAsync<WebSocketException>(() => FakeInspector.ConnectAsync(opened.Port()));
        }

        [Fact]
        public async Task SemRegistroNoPrazo_AConexaoCai()
        {
            await using var rig = await InspectorTest.RigAsync(
                new PluginInspectorLimits { HandshakeTimeout = TimeSpan.FromMilliseconds(300) });
            rig.Save(PluginRig.Button("b1"));
            var opened = await rig.OpenAsync();
            await using var silent = await FakeInspector.ConnectAsync(opened.Port());

            await silent.WaitClosedAsync();

            Assert.True(rig.Manager.InspectorIsOpen(opened.Id));
        }

        [Fact]
        public async Task ContextoEAcaoQueAPaginaMandar_SaoIgnorados()
        {
            await using var rig = await InspectorTest.RigAsync();
            await rig.InstallAsync(InspectorTest.Package("com.example.other"));
            var other = new DeckButton
            {
                Id = "o1", Column = 2, Action = PluginRig.Action(PluginZip.Counter, "com.example.other"),
            };
            rig.Save(PluginRig.Button("b1"), PluginRig.Button("b2", column: 1), other);
            var victim = PluginRig.Context("b2");
            var foreign = PluginDataStore.Context("o1", "tap", "com.example.other", PluginZip.Counter);
            var store = rig.Manager.Store(PluginZip.Id);
            var otherStore = rig.Manager.Store("com.example.other");
            await rig.UntilAsync(() => store.Get(victim) != null && otherStore.Get(foreign) != null, "the instances");
            store.SetSettings(victim, new JsonObject { ["mine"] = "b2" });
            otherStore.SetSettings(foreign, new JsonObject { ["mine"] = "o1" });
            otherStore.SetGlobal(new JsonObject { ["token"] = "do-outro-plugin" });

            await using var inspector = await FakeInspector.OpenAsync(await rig.OpenAsync("b1"));
            foreach (var context in new[] { victim, foreign, "com.example.other" })
            {
                await inspector.CommandAsync("setSettings", new JsonObject { ["hacked"] = context }, context,
                    PluginZip.Toggle);
                await inspector.CommandAsync("getSettings", context: context, id: context);
                await inspector.CommandAsync("setGlobalSettings", new JsonObject { ["g"] = context }, context);
                await inspector.CommandAsync("getGlobalSettings", context: context, id: context);
            }
            await rig.UntilAsync(() => inspector.Count("didReceiveGlobalSettings") == 3, "the replies");

            Assert.Equal("b2", (string?)store.Get(victim)!.Settings["mine"]);
            Assert.Null(store.Get(victim)!.Settings["hacked"]);
            Assert.Equal("o1", (string?)otherStore.Get(foreign)!.Settings["mine"]);
            Assert.Equal("do-outro-plugin", (string?)otherStore.Global["token"]);
            Assert.Null(otherStore.Global["g"]);
            Assert.NotNull(store.Get(PluginRig.Context("b1"))!.Settings["hacked"]);
            foreach (var reply in inspector.Received)
            {
                var text = reply.ToJsonString();
                Assert.DoesNotContain("\"mine\"", text);
                Assert.DoesNotContain("do-outro-plugin", text);
                if ((string?)reply["event"] == "didReceiveSettings")
                    Assert.Equal(PluginRig.Context("b1"), (string?)reply["context"]);
            }
        }

        [Fact]
        public async Task ComandosDePlugin_NaoPassamPelaPagina()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            await using var inspector = await FakeInspector.OpenAsync(await rig.OpenAsync());

            foreach (var name in new[]
                     {
                         "setTitle", "setImage", "setState", "showOk", "showAlert", "switchToProfile", "keyDown",
                         "keyUp", "willAppear", "willDisappear", "didReceiveSettings", "didReceiveGlobalSettings",
                         "sendToPropertyInspector", "registerPlugin", "propertyInspectorDidAppear", "setFeedback",
                         "didReceiveDeepLink",
                     })
                await inspector.CommandAsync(name,
                    new JsonObject { ["title"] = "x", ["settings"] = new JsonObject(), ["state"] = 1 }, context);
            await inspector.SendTextAsync("{\"event\":\"setSettings\",\"payload\":{\"a\":1,\"a\":2}}");
            await inspector.SendTextAsync("nao e json");
            await inspector.CommandAsync("getResources", id: "r1");
            await inspector.CommandAsync("setResources", new JsonObject { ["f"] = "c:\\x" }, id: "r2");
            await inspector.CommandAsync("sendToPlugin", new JsonObject { ["marker"] = true }, "outro-contexto");
            await rig.UntilAsync(() => plugin.Events("sendToPlugin").Count == 1, "the marker");

            Assert.Equal(new[] { "deviceDidConnect", "willAppear", "titleParametersDidChange",
                    "propertyInspectorDidAppear", "didReceiveResources", "sendToPlugin" },
                plugin.Received.Select(m => (string)m["event"]!).ToArray());
            Assert.Equal(context, (string?)plugin.Last("sendToPlugin")["context"]);
            Assert.Equal(PluginZip.Counter, (string?)plugin.Last("sendToPlugin")["action"]);
            await rig.UntilAsync(() => inspector.Count("didReceiveResources") == 2, "the resources replies");
            Assert.Equal(new[] { "r1", "r2" }, inspector.Received.Select(m => (string?)m["id"]).ToArray());
            Assert.Null(rig.Manager.Store(PluginZip.Id).Get(context)!.Settings["a"]);
            Assert.NotEqual("x", rig.Look("b1")?.Title);
        }

        [Fact]
        public async Task MensagemGrandeDemais()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            var plugin = await rig.AppearedAsync(context);
            var opened = await rig.OpenAsync();
            await using var inspector = await FakeInspector.OpenAsync(opened);
            var store = rig.Manager.Store(PluginZip.Id);

            // Acima do limite de cada tipo: ignorada.
            await inspector.CommandAsync("setSettings", new JsonObject { ["big"] = new string('a', 70 * 1024) });
            await inspector.CommandAsync("setGlobalSettings", new JsonObject { ["big"] = new string('a', 270 * 1024) });
            await inspector.CommandAsync("sendToPlugin", new JsonObject { ["big"] = new string('a', 270 * 1024) });
            await inspector.CommandAsync("getSettings", id: "ok");
            await rig.UntilAsync(() => inspector.Count("didReceiveSettings") == 1, "the reply");
            Assert.Null(store.Get(context)!.Settings["big"]);
            Assert.Null(store.Global["big"]);
            Assert.Empty(plugin.Events("sendToPlugin"));

            // Acima do limite da conexao: cai, e a sessao acaba.
            try { await inspector.CommandAsync("logMessage", new JsonObject { ["message"] = new string('a', 400 * 1024) }); }
            catch (WebSocketException) { }
            await inspector.WaitClosedAsync();
            await rig.UntilAsync(() => !rig.Manager.InspectorIsOpen(opened.Id), "the end");
        }

        [Fact]
        public async Task MensagensDemais_EsperamAVez_ELogTemTeto()
        {
            await using var rig = await InspectorTest.RigAsync(new PluginInspectorLimits
                { MessagesPerSecond = 40, MessageBurst = 10, LogsPerMinute = 5 });
            rig.Save(PluginRig.Button("b1"));
            await using var inspector = await FakeInspector.OpenAsync(await rig.OpenAsync());
            var clock = Stopwatch.StartNew();

            for (var i = 0; i < 40; i++)
                await inspector.CommandAsync("logMessage", new JsonObject { ["message"] = "linha " + i });
            await inspector.CommandAsync("getSettings", id: "fim");
            await rig.UntilAsync(() => inspector.Count("didReceiveSettings") == 1, "the last message", 20);

            // 41 mensagens, 10 de rajada, 40 por segundo.
            Assert.True(clock.Elapsed > TimeSpan.FromMilliseconds(500), clock.Elapsed.ToString());
            Assert.Equal(5, rig.Logs.Split('\n').Count(l => l.Contains("settings screen: linha")));
        }

        [Fact]
        public async Task OpenUrl_PassaPeloMesmoFiltroDosPlugins()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            await using var inspector = await FakeInspector.OpenAsync(await rig.OpenAsync());

            foreach (var url in new[]
                     {
                         "file:///c:/windows/system32/calc.exe", "javascript:alert(1)", "ms-settings:", "calc.exe",
                         "https://example.invalid/um", "https://example.invalid/dois",
                     })
                await inspector.CommandAsync("openUrl", new JsonObject { ["url"] = url });
            await inspector.CommandAsync("getSettings", id: "fim");
            await rig.UntilAsync(() => inspector.Count("didReceiveSettings") == 1, "the last message");

            // O segundo https cai no intervalo minimo.
            Assert.Equal(new[] { "https://example.invalid/um" }, rig.Opener.Opened.Select(u => u.AbsoluteUri));
        }

        [Fact]
        public async Task ConversaEntrePaginaEPlugin()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"), PluginRig.Button("b2", column: 1));
            var (one, two) = (PluginRig.Context("b1"), PluginRig.Context("b2"));
            var plugin = await rig.AppearedAsync(two);
            await rig.AppearedAsync(one);
            var store = rig.Manager.Store(PluginZip.Id);
            var first = await rig.OpenAsync("b1");
            var inspector1 = await FakeInspector.OpenAsync(first);
            await using var inspector2 = await FakeInspector.OpenAsync(await rig.OpenAsync("b2"));
            await rig.UntilAsync(() => plugin.Events("propertyInspectorDidAppear").Count == 2, "both appear");
            Assert.Equal(PluginZip.Counter, (string?)plugin.Last("propertyInspectorDidAppear", one)["action"]);
            Assert.Equal("droiddeck-virtual", (string?)plugin.Last("propertyInspectorDidAppear", one)["device"]);

            // Pagina -> plugin: guardado, e o plugin recebe didReceiveSettings sem id. A ordem
            // das mensagens e mantida.
            await inspector1.CommandAsync("setSettings", new JsonObject { ["step"] = 5 }, id: "ignorado");
            await inspector1.CommandAsync("sendToPlugin", JsonValue.Create("texto"));
            await rig.UntilAsync(() => plugin.Events("sendToPlugin").Count == 1, "sendToPlugin");
            var received = plugin.Last("didReceiveSettings", one);
            Assert.Equal(5, (int)received["payload"]!["settings"]!["step"]!);
            Assert.False(received.ContainsKey("id"));
            Assert.Equal("texto", (string?)plugin.Last("sendToPlugin", one)["payload"]);
            Assert.Equal(5, (int)store.Get(one)!.Settings["step"]!);
            var events = plugin.Events();
            Assert.True(events.IndexOf("didReceiveSettings:" + one) < events.IndexOf("sendToPlugin:" + one));
            Assert.Equal(0, inspector1.Count("didReceiveSettings")); // quem mudou nao recebe de volta

            // Persistido cifrado, como as demais configuracoes.
            rig.Manager.Store(PluginZip.Id).Flush();
            Assert.DoesNotContain("step", File.ReadAllText(rig.DataFile));

            // Plugin -> pagina: so a tela aberta daquela instancia.
            await plugin.CommandAsync("sendToPropertyInspector", two, new JsonObject { ["para"] = "b2" });
            await rig.UntilAsync(() => inspector2.Count("sendToPropertyInspector") == 1, "the second inspector");
            Assert.Equal(two, (string?)inspector2.Last("sendToPropertyInspector")!["context"]);
            await plugin.CommandAsync("setSettings", one, new JsonObject { ["count"] = 9 });
            await rig.UntilAsync(() => inspector1.Count("didReceiveSettings") == 1, "plugin setSettings");
            Assert.Equal(9, (int)inspector1.Last("didReceiveSettings")!["payload"]!["settings"]!["count"]!);
            Assert.Equal(0, inspector1.Count("sendToPropertyInspector"));
            Assert.Equal(0, inspector2.Count("didReceiveSettings"));

            // Globais, nos dois sentidos.
            await inspector1.CommandAsync("setGlobalSettings", new JsonObject { ["note"] = "da pagina" });
            await rig.UntilAsync(() => plugin.Received.Any(m => (string?)m["event"] == "didReceiveGlobalSettings"
                && (string?)m["payload"]!["settings"]!["note"] == "da pagina" && !m.ContainsKey("id")), "to plugin");
            await rig.UntilAsync(() => inspector2.Count("didReceiveGlobalSettings") == 1, "to the other inspector");
            Assert.Equal(0, inspector1.Count("didReceiveGlobalSettings"));
            await plugin.CommandAsync("setGlobalSettings", plugin.Uuid, new JsonObject { ["note"] = "do plugin" });
            await rig.UntilAsync(() => inspector1.Count("didReceiveGlobalSettings") == 1
                && inspector2.Count("didReceiveGlobalSettings") == 2, "from plugin");
            Assert.Equal("do plugin",
                (string?)inspector1.Last("didReceiveGlobalSettings")!["payload"]!["settings"]!["note"]);

            // Fechar avisa o plugin; o que for para uma tela fechada se perde.
            await inspector1.DisposeAsync();
            await rig.UntilAsync(() => plugin.Events("propertyInspectorDidDisappear")
                .Contains("propertyInspectorDidDisappear:" + one), "disappear");
            await plugin.CommandAsync("sendToPropertyInspector", one, new JsonObject());
            await plugin.CommandAsync("sendToPropertyInspector", "contexto-qualquer", new JsonObject());
            await plugin.CommandAsync("sendToPropertyInspector", two, new JsonObject { ["fim"] = true });
            await rig.UntilAsync(() => inspector2.Count("sendToPropertyInspector") == 2, "still open");
            Assert.Equal(new[] { "propertyInspectorDidDisappear:" + one }, plugin.Events("propertyInspectorDidDisappear"));
        }

        [Fact]
        public async Task AbertaEnquantoOPluginSobe_ApareceDepoisDoWillAppear()
        {
            await using var rig = await InspectorTest.RigAsync();
            var release = new TaskCompletionSource();
            rig.Launcher.OnMessage = async (_, message) =>
            {
                if ((string?)message["event"] == "deviceDidConnect") await release.Task;
            };
            rig.Save(PluginRig.Button("b1"));
            var context = PluginRig.Context("b1");
            await using var inspector = await FakeInspector.OpenAsync(await rig.OpenAsync());
            await inspector.CommandAsync("sendToPlugin", new JsonObject { ["cedo"] = true });
            release.SetResult();

            await rig.UntilAsync(() => rig.Launcher.Launched.LastOrDefault()?.Events("sendToPlugin").Count == 1, "delivery");
            var events = rig.Launcher.Current.Events();
            Assert.True(events.IndexOf("willAppear:" + context)
                < events.IndexOf("propertyInspectorDidAppear:" + context));
            Assert.True(events.IndexOf("propertyInspectorDidAppear:" + context)
                < events.IndexOf("sendToPlugin:" + context));
        }
    }

    public class PluginInspectorEndpointTests : IClassFixture<ServerFactory>
    {
        private readonly WebApplicationFactory<DroidDeck.Program> _factory;

        public PluginInspectorEndpointTests(ServerFactory factory) => _factory = factory;

        private static PluginsController.InspectorRequest Request() =>
            new() { ButtonId = "b1", Slot = "tap", Plugin = PluginZip.Id, Action = PluginZip.Counter };

        private static PluginsController Controller(PluginRig rig, string ip, string? header = null)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            context.Connection.LocalPort = 4999;
            if (header != null) context.Request.Headers[header] = "for=192.168.0.9";
            return new PluginsController(rig.Manager) { ControllerContext = new ControllerContext { HttpContext = context } };
        }

        [Theory]
        [InlineData("192.168.0.9", null)]
        [InlineData("10.0.0.2", null)]
        [InlineData("::ffff:192.168.0.9", null)]
        [InlineData("127.0.0.1", "X-Forwarded-For")]
        [InlineData("127.0.0.1", "Forwarded")]
        public async Task DeForaOuRepassado_NaoCriaNemVeNemFechaSessao(string ip, string? header)
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var existing = await rig.OpenAsync();
            var controller = Controller(rig, ip, header);

            var results = new[]
            {
                await controller.OpenInspector(Request()),
                controller.InspectorStatus(existing.Id),
                controller.CloseInspector(existing.Id),
            };

            Assert.All(results, r => Assert.Equal(403, Assert.IsType<ObjectResult>(r).StatusCode));
            Assert.True(rig.Manager.InspectorIsOpen(existing.Id));
            Assert.Equal(1, rig.Manager.Inspectors.Count);
        }

        [Fact]
        public async Task DoPc_CriaEFecha_EAPortaDoConfiguradorVaiNaPolitica()
        {
            await using var rig = await InspectorTest.RigAsync();
            rig.Save(PluginRig.Button("b1"));
            var controller = Controller(rig, "127.0.0.1");

            var created = Assert.IsType<OkObjectResult>(await controller.OpenInspector(Request()));

            var opened = Assert.IsType<PluginInspectorOpened>(created.Value);
            var page = await InspectorTest.GetAsync(opened, "ui/pi.html");
            Assert.Contains("frame-ancestors http://localhost:4999 http://127.0.0.1:4999",
                page.headers["Content-Security-Policy"]);
            Assert.IsType<OkResult>(controller.InspectorStatus(opened.Id));
            Assert.IsType<OkResult>(controller.CloseInspector(opened.Id));
            Assert.IsType<NotFoundResult>(controller.InspectorStatus(opened.Id));
        }

        [Fact]
        public async Task PelaRede_MesmoComAChave_ERecusado()
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", ApiKeyProvider.GetKey());

            var response = await client.PostAsync("/api/plugins/inspector",
                new StringContent("{\"buttonId\":\"b1\"}", Encoding.UTF8, "application/json"));
            var anonymous = await _factory.CreateClient().PostAsync("/api/plugins/inspector",
                new StringContent("{}", Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        /// <summary>O TestServer nao tem IP remoto: aqui ele passa a ser o proprio PC.</summary>
        private sealed class FromThisPc : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                app.Use((context, following) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Loopback;
                    return following();
                });
                next(app);
            };
        }

        /// <summary>
        /// A tela do plugin tem origem opaca ("null"); sem o sandbox, seria outro endereco de
        /// loopback. Nos dois casos o navegador marca o pedido, e a chave nao sai.
        /// </summary>
        [Theory]
        [InlineData("null", null)]
        [InlineData("null", "cross-site")]
        [InlineData(null, "cross-site")]
        [InlineData(null, "same-site")]
        [InlineData("http://127.0.0.1:51234", "same-site")]
        [InlineData("http://127.0.0.1:51234", "cross-site")]
        public async Task ChaveLocal_NaoSaiParaATelaDoPlugin(string? origin, string? fetchSite)
        {
            await using var factory = _factory.WithWebHostBuilder(b =>
                b.ConfigureServices(s => s.AddSingleton<IStartupFilter, FromThisPc>()));
            var client = factory.CreateClient();
            // O caso normal responde: sem isso as recusas abaixo nao provariam nada.
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pairing/local-key")).StatusCode);

            var request = new HttpRequestMessage(HttpMethod.Get, "/api/pairing/local-key");
            if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
            if (fetchSite != null) request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain(ApiKeyProvider.GetKey(), await response.Content.ReadAsStringAsync());
            if (origin == "null")
                Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        }
    }
}
