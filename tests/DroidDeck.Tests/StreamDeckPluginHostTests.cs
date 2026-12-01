using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DroidDeck.Plugins;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>Pasta .sdPlugin descartavel.</summary>
    internal sealed class TempPlugin : IDisposable
    {
        public const string ActionUuid = "com.example.fake.action";
        private readonly string _base = Path.Combine(Path.GetTempPath(), "droiddeck-sdplugin-" + Guid.NewGuid().ToString("N"));
        public string Root { get; }
        public string Folder { get; }

        public TempPlugin(string codePath = "bin/plugin.js", string extra = "")
        {
            Root = _base;
            Folder = Path.Combine(_base, "com.example.fake.sdPlugin");
            Write("bin/plugin.js", "// fake");
            Write("icon.png", "png");
            Manifest(codePath, extra);
        }

        public void Manifest(string codePath, string extra = "") => Write("manifest.json",
            "{ \"UUID\": \"com.example.fake\", \"Name\": \"Fake\", \"Version\": \"1.0.0.0\", " +
            "\"CodePath\": " + System.Text.Json.JsonSerializer.Serialize(codePath) + ", " + extra +
            "\"Actions\": [ { \"UUID\": \"" + ActionUuid + "\", \"Name\": \"A\", \"States\": [ {}, {} ] } ] }");

        public void Write(string relative, string content)
        {
            var path = Path.Combine(Folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(_base, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public class StreamDeckPluginManifestTests
    {
        [Fact]
        public void Load_ManifestValido_DevolveEntradaDentroDaPasta()
        {
            using var plugin = new TempPlugin();

            var manifest = PluginManifest.Load(plugin.Folder);

            Assert.Equal(PluginRuntime.Node, manifest.Runtime);
            Assert.Equal("com.example.fake", manifest.Uuid);
            Assert.Equal(Path.Combine(plugin.Folder, "bin", "plugin.js"), manifest.EntryPoint);
            Assert.Equal(2, Assert.Single(manifest.Actions).StateCount);
        }

        [Fact]
        public void Load_CodePathWin_TemPrioridadeEPodeSerExe()
        {
            using var plugin = new TempPlugin("bin/plugin.js", "\"CodePathWin\": \"Counter.exe\", ");
            plugin.Write("Counter.exe", "MZ");

            var manifest = PluginManifest.Load(plugin.Folder);

            Assert.Equal(PluginRuntime.Native, manifest.Runtime);
            Assert.EndsWith("Counter.exe", manifest.EntryPoint);
        }

        [Fact]
        public void Load_CodePathWinForaDaPasta_FalhaMesmoComCodePathValido()
        {
            using var plugin = new TempPlugin("bin/plugin.js", "\"CodePathWin\": \"../outside.js\", ");
            File.WriteAllText(Path.Combine(plugin.Root, "outside.js"), "x");

            Assert.Throws<PluginManifestException>(() => PluginManifest.Load(plugin.Folder));
        }

        [Theory]
        [InlineData("../outside.js")]
        [InlineData("..\\outside.js")]
        [InlineData("bin/../../outside.js")]
        [InlineData("bin/../bin/plugin.js")]
        [InlineData("/Windows/System32/cmd.exe")]
        [InlineData("\\\\server\\share\\x.js")]
        [InlineData("C:\\Windows\\System32\\cmd.exe")]
        [InlineData("C:outside.js")]
        [InlineData("bin/plugin.js:stream.js")]
        [InlineData("bin/missing.js")]
        [InlineData("run.bat")]
        [InlineData("run.cmd")]
        [InlineData("index.html")]
        [InlineData("icon.png")]
        public void Load_CodePathPerigosoOuSemSuporte_Falha(string codePath)
        {
            using var plugin = new TempPlugin(codePath);
            File.WriteAllText(Path.Combine(plugin.Root, "outside.js"), "x");
            plugin.Write("run.bat", "echo");
            plugin.Write("run.cmd", "echo");
            plugin.Write("index.html", "<html>");

            Assert.Throws<PluginManifestException>(() => PluginManifest.Load(plugin.Folder));
        }

        [Fact]
        public void Load_JuncaoApontandoParaFora_Falha()
        {
            using var plugin = new TempPlugin("link/outside.js");
            var outside = Directory.CreateDirectory(Path.Combine(plugin.Root, "outside")).FullName;
            File.WriteAllText(Path.Combine(outside, "outside.js"), "x");
            var link = Path.Combine(plugin.Folder, "link");
            // Juncao nao exige administrador.
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
            {
                mklink.WaitForExit(10000);
            }
            Assert.True(File.Exists(Path.Combine(link, "outside.js")));

            try { Assert.Throws<PluginManifestException>(() => PluginManifest.Load(plugin.Folder)); }
            finally { Directory.Delete(link); }
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        [InlineData("{}")]
        [InlineData("{ \"CodePath\": 5 }")]
        [InlineData("{ \"CodePath\": \"bin/plugin.js\" }")]
        [InlineData("{ \"CodePath\": \"bin/plugin.js\", \"Actions\": [ 1 ] }")]
        [InlineData("{ \"CodePath\": \"bin/plugin.js\", \"OS\": [ { \"Platform\": \"mac\" } ], \"Actions\": [ { \"UUID\": \"a\" } ] }")]
        public void Load_ManifestInvalido_LancaPluginManifestException(string json)
        {
            using var plugin = new TempPlugin();
            plugin.Write("manifest.json", json);

            Assert.Throws<PluginManifestException>(() => PluginManifest.Load(plugin.Folder));
        }
    }

    /// <summary>Plugin falso: um ClientWebSocket no lugar do processo.</summary>
    internal sealed class FakeLauncher : IPluginLauncher, IPluginProcess
    {
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<PluginLaunchRequest> Launched { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public Task<int> Exited => _exited.Task;

        public IPluginProcess Launch(PluginLaunchRequest request, Action<string> output)
        {
            Launched.TrySetResult(request);
            return this;
        }

        public void Exit(int code) => _exited.TrySetResult(code);
        public void Dispose() => Disposed = true;
    }

    internal sealed class FakeSession : IAsyncDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        public TempPlugin Plugin { get; } = new();
        public FakeLauncher Launcher { get; } = new();
        public PluginHost Host { get; private set; } = null!;
        public ClientWebSocket Socket { get; private set; } = new();
        public Task Starting { get; private set; } = null!;
        public PluginLaunchRequest Request { get; private set; } = null!;
        public string Argument(string flag) => Request.Arguments[Request.Arguments.ToList().IndexOf(flag) + 1];
        public Uri Url => new($"ws://127.0.0.1:{Argument("-port")}");
        public string Uuid => Argument("-pluginUUID");

        public readonly ConcurrentQueue<PluginActionSnapshot> Changes = new();
        public readonly ConcurrentQueue<string> Urls = new();
        public readonly ConcurrentQueue<(string, PluginFeedback)> Feedback = new();

        public static async Task<FakeSession> LaunchAsync(PluginHostOptions? options = null)
        {
            var session = new FakeSession();
            session.Host = new PluginHost(PluginManifest.Load(session.Plugin.Folder),
                options ?? new PluginHostOptions { NodePath = "node-fake.exe" }, session.Launcher);
            session.Host.InstanceChanged += session.Changes.Enqueue;
            session.Host.OpenUrlRequested += session.Urls.Enqueue;
            session.Host.Feedback += (c, f) => session.Feedback.Enqueue((c, f));
            session.Starting = session.Host.StartAsync();
            session.Request = await session.Launcher.Launched.Task.WaitAsync(Wait);
            return session;
        }

        public static async Task<FakeSession> RegisteredAsync(PluginHostOptions? options = null)
        {
            var session = await LaunchAsync(options);
            await session.RegisterAsync();
            var connected = await session.ReceiveAsync();
            Assert.Equal("deviceDidConnect", (string?)connected["event"]);
            return session;
        }

        public async Task RegisterAsync()
        {
            await Socket.ConnectAsync(Url, CancellationToken.None).WaitAsync(Wait);
            await SendAsync(new JsonObject { ["event"] = Argument("-registerEvent"), ["uuid"] = Uuid });
            await Starting.WaitAsync(Wait);
        }

        public Task SendAsync(JsonNode message) => SendRawAsync(message.ToJsonString());

        public Task SendRawAsync(string text) => SendRawAsync(Socket, text);

        public static Task SendRawAsync(ClientWebSocket socket, string text) =>
            socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None)
                .WaitAsync(Wait);

        public async Task<JsonObject> ReceiveAsync() =>
            JsonNode.Parse(await ReceiveTextAsync(Socket) ?? throw new InvalidOperationException("closed"))!.AsObject();

        /// <summary>null quando o host fechou a conexao.</summary>
        public static async Task<string?> ReceiveTextAsync(ClientWebSocket socket)
        {
            var buffer = new byte[8192];
            using var message = new MemoryStream();
            using var timeout = new CancellationTokenSource(Wait);
            try
            {
                while (true)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
                    if (result.MessageType == WebSocketMessageType.Close) return null;
                    message.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage) return Encoding.UTF8.GetString(message.ToArray());
                }
            }
            catch (WebSocketException) { return null; }
        }

        /// <summary>
        /// Barreira: o host processa as mensagens em ordem, entao quando a resposta chega tudo o
        /// que foi mandado antes ja foi tratado.
        /// </summary>
        public async Task<JsonObject> SyncAsync()
        {
            await SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = Uuid, ["id"] = "sync" });
            var reply = await ReceiveAsync();
            Assert.Equal("didReceiveGlobalSettings", (string?)reply["event"]);
            return reply;
        }

        public async ValueTask DisposeAsync()
        {
            Socket.Dispose();
            await Host.DisposeAsync();
            Plugin.Dispose();
        }
    }

    public class StreamDeckPluginHostTests
    {
        private static JsonObject Command(string name, string? context, JsonObject? payload = null)
        {
            var command = new JsonObject { ["event"] = name };
            if (context != null) command["context"] = context;
            if (payload != null) command["payload"] = payload;
            return command;
        }

        [Fact]
        public async Task Start_PassaOsArgumentosERegistra()
        {
            await using var session = await FakeSession.LaunchAsync();

            var args = session.Request.Arguments;
            Assert.Equal("node-fake.exe", session.Request.FileName);
            Assert.Equal(session.Plugin.Folder, session.Request.WorkingDirectory);
            Assert.EndsWith("plugin.js", args[0]);
            Assert.Equal(9, args.Count);
            var info = JsonNode.Parse(session.Argument("-info"))!;
            Assert.Equal("windows", (string?)info["application"]!["platform"]);
            Assert.Equal("com.example.fake", (string?)info["plugin"]!["uuid"]);
            Assert.Equal(5, (int)info["devices"]![0]!["size"]!["columns"]!);
            Assert.False(session.Starting.IsCompleted);

            await session.RegisterAsync();
            var connected = await session.ReceiveAsync();
            Assert.Equal("deviceDidConnect", (string?)connected["event"]);
            Assert.Equal((string?)info["devices"]![0]!["id"], (string?)connected["device"]);
        }

        [Fact]
        public async Task EventosDeAcao_TemOFormatoDoProtocolo()
        {
            await using var session = await FakeSession.RegisteredAsync();

            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 2, 1, new JsonObject { ["count"] = 7 });
            await session.Host.KeyDownAsync(context);
            await session.Host.KeyUpAsync(context);
            await session.Host.WillDisappearAsync(context);

            foreach (var name in new[] { "willAppear", "keyDown", "keyUp", "willDisappear" })
            {
                var message = await session.ReceiveAsync();
                Assert.Equal(name, (string?)message["event"]);
                Assert.Equal(context, (string?)message["context"]);
                Assert.Equal(TempPlugin.ActionUuid, (string?)message["action"]);
                Assert.NotNull(message["device"]);
                var payload = message["payload"]!;
                Assert.Equal(7, (int)payload["settings"]!["count"]!);
                Assert.Equal(2, (int)payload["coordinates"]!["column"]!);
                Assert.Equal(1, (int)payload["coordinates"]!["row"]!);
                Assert.Equal("Keypad", (string?)payload["controller"]);
                Assert.False((bool)payload["isInMultiAction"]!);
                // Dois estados sem DisableAutomaticStates: o host alterna ao soltar a tecla.
                Assert.Equal(name == "willDisappear" ? 1 : 0, (int)payload["state"]!);
            }
            Assert.Null(session.Host.GetInstance(context));
            await Assert.ThrowsAsync<ArgumentException>(() => session.Host.KeyDownAsync(context));
        }

        [Fact]
        public async Task Comandos_AtualizamAInstanciaERespondem()
        {
            await using var session = await FakeSession.RegisteredAsync();
            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 0, 0);
            await session.ReceiveAsync();

            await session.SendAsync(Command("setTitle", context, new JsonObject { ["title"] = "todos" }));
            await session.SendAsync(Command("setTitle", context, new JsonObject { ["title"] = "um", ["state"] = 1 }));
            await session.SendAsync(Command("setTitle", context, new JsonObject { ["title"] = "so software", ["target"] = 2 }));
            await session.SendAsync(Command("setImage", context, new JsonObject { ["image"] = "data:image/png;base64,AAAA" }));
            await session.SendAsync(Command("setSettings", context, new JsonObject { ["count"] = 3 }));
            await session.SendAsync(Command("showOk", context));
            await session.SendAsync(Command("showAlert", context));
            await session.SyncAsync();

            var snapshot = session.Host.GetInstance(context)!;
            Assert.Equal("todos", snapshot.Title);
            Assert.Equal("data:image/png;base64,AAAA", snapshot.Image);
            Assert.Equal(3, (int)snapshot.Settings["count"]!);
            Assert.Equal(new[] { (context, PluginFeedback.Ok), (context, PluginFeedback.Alert) }, session.Feedback.ToArray());

            await session.SendAsync(Command("setState", context, new JsonObject { ["state"] = 1 }));
            await session.SyncAsync();
            Assert.Equal("um", session.Host.GetInstance(context)!.Title);
            Assert.Equal(1, session.Changes.Last().State);

            // Sem title/image = voltar ao padrao.
            await session.SendAsync(Command("setTitle", context, new JsonObject()));
            await session.SendAsync(Command("setImage", context, new JsonObject()));
            await session.SyncAsync();
            Assert.Null(session.Host.GetInstance(context)!.Title);
            Assert.Null(session.Host.GetInstance(context)!.Image);

            var request = Command("getSettings", context);
            request["id"] = "abc";
            await session.SendAsync(request);
            var settings = await session.ReceiveAsync();
            Assert.Equal("didReceiveSettings", (string?)settings["event"]);
            Assert.Equal("abc", (string?)settings["id"]);
            Assert.Equal(context, (string?)settings["context"]);
            Assert.Equal(3, (int)settings["payload"]!["settings"]!["count"]!);

            await session.SendAsync(Command("setGlobalSettings", session.Uuid, new JsonObject { ["token"] = "t" }));
            var global = await session.SyncAsync();
            Assert.Equal("sync", (string?)global["id"]);
            Assert.Equal("t", (string?)global["payload"]!["settings"]!["token"]);
            Assert.Equal("t", (string?)session.Host.GlobalSettings["token"]);

            await session.SendAsync(Command("logMessage", null, new JsonObject { ["message"] = "ola" }));
            await session.SendAsync(Command("openUrl", null, new JsonObject { ["url"] = "https://example.invalid/" }));
            await session.SyncAsync();
            Assert.Contains("plugin: ola", session.Host.RecentLog);
            Assert.Equal("https://example.invalid/", Assert.Single(session.Urls));
        }

        [Fact]
        public async Task SetImage_CaminhoSoValeDentroDaPasta()
        {
            await using var session = await FakeSession.RegisteredAsync();
            File.WriteAllText(Path.Combine(session.Plugin.Root, "secret.png"), "x");
            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 0, 0);
            await session.ReceiveAsync();

            await session.SendAsync(Command("setImage", context, new JsonObject { ["image"] = "icon.png" }));
            await session.SyncAsync();
            var inside = Path.Combine(session.Plugin.Folder, "icon.png");
            Assert.Equal(inside, session.Host.GetInstance(context)!.Image);

            foreach (var bad in new[] { "../secret.png", Path.Combine(session.Plugin.Root, "secret.png"), "file:///c:/x.png" })
                await session.SendAsync(Command("setImage", context, new JsonObject { ["image"] = bad }));
            await session.SyncAsync();
            Assert.Equal(inside, session.Host.GetInstance(context)!.Image);

            await session.SendAsync(Command("setImage", context, new JsonObject { ["image"] = "<svg/>" }));
            await session.SyncAsync();
            Assert.Equal("<svg/>", session.Host.GetInstance(context)!.Image);
        }

        [Fact]
        public async Task MensagensHostis_NaoDerrubamNemMudamNada()
        {
            await using var session = await FakeSession.RegisteredAsync();
            var context = await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 0, 0);
            await session.ReceiveAsync();
            session.Host.Feedback += (_, _) => throw new InvalidOperationException("assinante com defeito");

            var hostile = new List<string>
            {
                "", "not json", "null", "42", "\"text\"", "[]", "{}",
                "{\"event\":5}",
                "{\"event\":\"setTitle\"}",
                "{\"event\":\"a\",\"event\":\"b\"}",
                "{\"event\":\"setSettings\",\"context\":\"" + context + "\",\"payload\":[1]}",
                "{\"event\":\"setSettings\",\"context\":\"" + context + "\",\"payload\":{\"a\":1,\"a\":2}}",
                "{\"event\":\"setSettings\",\"context\":{},\"payload\":{}}",
                "{\"event\":\"setSettings\",\"context\":\"" + context + "\",\"payload\":{\"x\":[{\"b\":1,\"b\":2}]}}",
                "{\"event\":\"setState\",\"context\":\"" + context + "\",\"payload\":{\"state\":2}}",
                "{\"event\":\"setState\",\"context\":\"" + context + "\",\"payload\":{\"state\":-1}}",
                "{\"event\":\"setState\",\"context\":\"" + context + "\",\"payload\":{\"state\":1.5}}",
                "{\"event\":\"setState\",\"context\":\"" + context + "\",\"payload\":{\"state\":\"1\"}}",
                "{\"event\":\"setTitle\",\"context\":\"" + context + "\",\"payload\":{\"title\":5}}",
                "{\"event\":\"setTitle\",\"context\":\"" + context + "\",\"payload\":{\"title\":\"x\",\"state\":99}}",
                "{\"event\":\"setTitle\",\"context\":\"nobody\",\"payload\":{\"title\":\"x\"}}",
                "{\"event\":\"getSettings\",\"context\":\"nobody\"}",
                "{\"event\":\"getGlobalSettings\",\"context\":\"wrong\"}",
                "{\"event\":\"setGlobalSettings\",\"context\":\"wrong\",\"payload\":{\"a\":1}}",
                "{\"event\":\"openUrl\",\"payload\":{\"url\":[]}}",
                "{\"event\":\"switchToProfile\",\"context\":\"x\"}",
                new string('[', 100_000),
                "{\"event\":\"logMessage\",\"payload\":{\"message\":\"" + new string('a', 200_000) + "\"}}",
                "{\"event\":\"showOk\",\"context\":\"" + context + "\"}",
            };
            foreach (var message in hostile) await session.SendRawAsync(message);
            var global = await session.SyncAsync();

            var snapshot = session.Host.GetInstance(context)!;
            Assert.Null(snapshot.Title);
            Assert.Equal(0, snapshot.State);
            Assert.Empty(snapshot.Settings);
            Assert.Empty(global["payload"]!["settings"]!.AsObject());
            Assert.Empty(session.Urls);
            // As configuracoes continuam utilizaveis depois de tudo isso.
            await session.Host.KeyDownAsync(context);
            Assert.Equal("keyDown", (string?)(await session.ReceiveAsync())["event"]);
            Assert.All(session.Host.RecentLog, line => Assert.True(line.Length <= 2003));
            Assert.True(session.Host.RecentLog.Count <= 500);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MensagemGrandeDemaisOuBinaria_FechaAConexaoSemDerrubarOHost(bool binary)
        {
            await using var session = await FakeSession.RegisteredAsync(
                new PluginHostOptions { NodePath = "node-fake.exe", MaxMessageBytes = 1024 });
            var disconnected = new TaskCompletionSource();
            session.Host.Disconnected += () => disconnected.TrySetResult();

            if (binary)
                await session.Socket.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, CancellationToken.None);
            else
                await session.SendRawAsync(new string('x', 5000));

            Assert.Null(await FakeSession.ReceiveTextAsync(session.Socket));
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await session.Host.WillAppearAsync(TempPlugin.ActionUuid, 0, 0);
        }

        [Fact]
        public async Task Registro_SoAceitaOEsperado()
        {
            await using var session = await FakeSession.LaunchAsync();
            var attempts = new[]
            {
                "{\"event\":\"registerPlugin\",\"uuid\":\"wrong\"}",
                "{\"event\":\"registerPropertyInspector\",\"uuid\":\"" + session.Uuid + "\"}",
                "{\"event\":\"setTitle\"}",
                "garbage",
                "{\"event\":\"registerPlugin\",\"uuid\":\"" + new string('a', 10_000) + "\"}",
            };
            foreach (var attempt in attempts)
            {
                using var intruder = new ClientWebSocket();
                await intruder.ConnectAsync(session.Url, CancellationToken.None);
                await FakeSession.SendRawAsync(intruder, attempt);
                Assert.Null(await FakeSession.ReceiveTextAsync(intruder));
            }

            // Pagina aberta no navegador: tem Origin, mesmo sabendo o segredo.
            using (var browser = new ClientWebSocket())
            {
                browser.Options.SetRequestHeader("Origin", "https://example.invalid");
                await Assert.ThrowsAsync<WebSocketException>(() => browser.ConnectAsync(session.Url, CancellationToken.None));
            }
            using (var http = new HttpClient())
            {
                var response = await http.GetAsync($"http://127.0.0.1:{session.Argument("-port")}/");
                Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
            }
            Assert.False(session.Starting.IsCompleted);

            await session.RegisterAsync();

            // O segredo ja foi usado: nao registra de novo.
            using var second = new ClientWebSocket();
            await Assert.ThrowsAsync<WebSocketException>(() => second.ConnectAsync(session.Url, CancellationToken.None));
        }

        [Fact]
        public async Task Registro_ConexaoMudaEDerrubada()
        {
            await using var session = await FakeSession.LaunchAsync(
                new PluginHostOptions { NodePath = "node-fake.exe", HandshakeTimeout = TimeSpan.FromMilliseconds(300) });
            using var silent = new ClientWebSocket();
            await silent.ConnectAsync(session.Url, CancellationToken.None);

            Assert.Null(await FakeSession.ReceiveTextAsync(silent));
            await session.RegisterAsync();
        }

        [Theory]
        [InlineData(true, "exited with code 3")]
        [InlineData(false, "did not register in time")]
        public async Task Start_SemRegistro_FalhaELimpa(bool exits, string expected)
        {
            await using var session = await FakeSession.LaunchAsync(new PluginHostOptions
            { NodePath = "node-fake.exe", RegistrationTimeout = TimeSpan.FromSeconds(exits ? 10 : 1) });
            if (exits) session.Launcher.Exit(3);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Starting);

            Assert.Contains(expected, error.Message);
            Assert.True(session.Launcher.Disposed);
        }
    }

    public class StreamDeckPluginProcessTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Dispose_EncerraAArvoreDeProcessos(bool parentExitsFirst)
        {
            // O PowerShell cria um neto (ping), escreve o PID dele e espera ou sai antes.
            var script = "$p = Start-Process ping -ArgumentList '-n','60','127.0.0.1' -NoNewWindow -PassThru " +
                         "-RedirectStandardOutput nul.txt; Write-Output \"pid=$($p.Id);\"" +
                         (parentExitsFirst ? "" : "; Start-Sleep 60");
            var folder = Directory.CreateTempSubdirectory("droiddeck-proc-").FullName;
            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var output = new StringBuilder();
            var pid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            var process = new SystemPluginLauncher().Launch(
                new PluginLaunchRequest(powershell, new[] { "-NoProfile", "-NonInteractive", "-Command", script }, folder),
                text =>
                {
                    lock (output)
                    {
                        output.Append(text);
                        var match = System.Text.RegularExpressions.Regex.Match(output.ToString(), @"pid=(\d+);");
                        if (match.Success) pid.TrySetResult(int.Parse(match.Groups[1].Value));
                    }
                });
            try
            {
                using var child = Process.GetProcessById(await pid.Task.WaitAsync(TimeSpan.FromSeconds(30)));
                if (parentExitsFirst) await process.Exited.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.False(child.HasExited);

                process.Dispose();

                Assert.True(child.WaitForExit(10000), "the grandchild survived");
                await process.Exited.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                process.Dispose();
                try { Directory.Delete(folder, true); }
                catch (IOException) { }
            }
        }
    }
}
