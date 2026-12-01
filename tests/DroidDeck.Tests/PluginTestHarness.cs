using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DroidDeck.Models;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>Monta um .streamDeckPlugin em memoria.</summary>
    internal static class PluginZip
    {
        public const string Id = "com.example.fake";
        public const string Counter = "com.example.fake.counter";
        public const string Toggle = "com.example.fake.toggle";
        public const string Dial = "com.example.fake.dial";

        public static byte[] Png(int width, int height, Color? color = null)
        {
            using var bitmap = new Bitmap(width, height);
            using (var g = Graphics.FromImage(bitmap)) g.Clear(color ?? Color.Red);
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        public static string Manifest(string id = Id, string version = "1.0.0.0", string codePath = "bin/plugin.js",
            string node = "20") => """
            {
              "UUID": "@ID", "Name": "Fake Plugin", "Version": "@VERSION", "Author": "Tests", "Description": "Fake",
              "Icon": "imgs/plugin", "CodePath": "@CODE", "Nodejs": { "Version": "@NODE" },
              "PropertyInspectorPath": "ui/pi.html",
              "Actions": [
                { "UUID": "com.example.fake.counter", "Name": "Counter", "Icon": "imgs/action",
                  "DisableAutomaticStates": true,
                  "States": [ { "Image": "imgs/even", "Title": "zero", "TitleAlignment": "top", "TitleColor": "#00ff00", "FontSize": 14 },
                              { "Image": "imgs/odd", "ShowTitle": false } ] },
                { "UUID": "com.example.fake.toggle", "Name": "Toggle", "Controllers": [ "Keypad", "Encoder" ],
                  "States": [ { "Image": "imgs/even" }, { "Image": "imgs/odd" } ] },
                { "UUID": "com.example.fake.dial", "Name": "Dial", "Controllers": [ "Encoder" ], "States": [ {} ] }
              ]
            }
            """.Replace("@ID", id).Replace("@VERSION", version).Replace("@CODE", codePath).Replace("@NODE", node);

        public static Dictionary<string, byte[]> Files(string? manifest = null)
        {
            const string root = "com.example.fake.sdPlugin/";
            return new Dictionary<string, byte[]>
            {
                [root + "manifest.json"] = Encoding.UTF8.GetBytes(manifest ?? Manifest()),
                [root + "bin/plugin.js"] = Encoding.UTF8.GetBytes("// fake"),
                [root + "imgs/even.png"] = Png(72, 72),
                [root + "imgs/even@2x.png"] = Png(288, 288, Color.Blue),
                [root + "imgs/odd.svg"] = Encoding.UTF8.GetBytes(
                    "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"72\" height=\"72\"><circle cx=\"36\" cy=\"36\" r=\"30\"/></svg>"),
                [root + "imgs/action.png"] = Png(20, 20),
            };
        }

        public static byte[] Build(Dictionary<string, byte[]>? files = null, Action<ZipArchiveEntry>? tweak = null)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, data) in files ?? Files())
                {
                    var entry = zip.CreateEntry(name);
                    tweak?.Invoke(entry);
                    using var stream = entry.Open();
                    stream.Write(data);
                }
            return ms.ToArray();
        }
    }

    /// <summary>Um "processo" de plugin: um cliente WebSocket que registra e anota o que recebe.</summary>
    internal sealed class FakePlugin : IPluginProcess
    {
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ClientWebSocket _socket = new();
        private readonly SemaphoreSlim _send = new(1, 1);

        public PluginLaunchRequest Request { get; }
        public ConcurrentQueue<JsonObject> Received { get; } = new();
        /// <summary>Reage a cada mensagem recebida, no proprio laco de leitura.</summary>
        public Func<FakePlugin, JsonObject, Task>? OnMessage { get; set; }
        public bool Disposed { get; private set; }
        public Task<int> Exited => _exited.Task;

        public FakePlugin(PluginLaunchRequest request) => Request = request;

        public string Argument(string flag) => Request.Arguments[Request.Arguments.ToList().IndexOf(flag) + 1];
        public string Uuid => Argument("-pluginUUID");

        public async Task RunAsync()
        {
            try
            {
                await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{Argument("-port")}"), CancellationToken.None);
                await SendAsync(new JsonObject { ["event"] = Argument("-registerEvent"), ["uuid"] = Uuid });
                var buffer = new byte[64 * 1024];
                using var message = new MemoryStream();
                while (_socket.State == WebSocketState.Open)
                {
                    var result = await _socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;
                    var json = JsonNode.Parse(Encoding.UTF8.GetString(message.ToArray()))!.AsObject();
                    message.SetLength(0);
                    Received.Enqueue(json);
                    if (OnMessage != null) await OnMessage(this, json);
                }
            }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException or IOException
                                          or OperationCanceledException or InvalidOperationException)
            {
            }
        }

        public async Task SendAsync(JsonNode message)
        {
            await _send.WaitAsync();
            try
            {
                await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text,
                    true, CancellationToken.None);
            }
            finally { _send.Release(); }
        }

        public Task CommandAsync(string name, string? context, JsonObject? payload = null)
        {
            var command = new JsonObject { ["event"] = name };
            if (context != null) command["context"] = context;
            if (payload != null) command["payload"] = payload;
            return SendAsync(command);
        }

        /// <summary>Os eventos recebidos sobre acoes, como "willAppear:contexto".</summary>
        public List<string> Events(params string[] names) => Received
            .Select(m => (name: (string)m["event"]!, context: (string?)m["context"]))
            .Where(m => names.Length == 0 || names.Contains(m.name))
            .Select(m => m.name + ":" + m.context).ToList();

        public JsonObject Last(string name, string? context = null) => Received.Last(m =>
            (string?)m["event"] == name && (context == null || (string?)m["context"] == context));

        public void Crash(int code = 1)
        {
            _socket.Abort();
            _exited.TrySetResult(code);
        }

        public void Dispose()
        {
            Disposed = true;
            _socket.Abort();
            _exited.TrySetResult(0);
        }
    }

    internal sealed class FakePluginLauncher : IPluginLauncher
    {
        public ConcurrentQueue<FakePlugin> Launched { get; } = new();
        /// <summary>Se devolver um codigo, o processo sai com ele sem registrar.</summary>
        public Func<int, int?>? ExitImmediately { get; set; }
        public Func<FakePlugin, JsonObject, Task>? OnMessage { get; set; }

        public FakePlugin Current => Launched.Last();
        public int Running => Launched.Count(p => !p.Disposed && !p.Exited.IsCompleted);

        public IPluginProcess Launch(PluginLaunchRequest request, Action<string> output)
        {
            var plugin = new FakePlugin(request) { OnMessage = OnMessage };
            Launched.Enqueue(plugin);
            if (ExitImmediately?.Invoke(Launched.Count) is { } code)
            {
                output("boom on startup");
                plugin.Crash(code);
            }
            else _ = Task.Run(plugin.RunAsync);
            return plugin;
        }
    }

    internal sealed class FakeNode : INodeLocator
    {
        public NodeInstall? Node { get; set; } = new("node-fake.exe", "24.1.0", 24);
        public int Calls;

        public NodeInstall? Locate()
        {
            Interlocked.Increment(ref Calls);
            return Node;
        }
    }

    internal sealed class FakeOpener : IUrlOpener
    {
        public ConcurrentQueue<Uri> Opened { get; } = new();
        public void Open(Uri url) => Opened.Enqueue(url);
    }

    internal sealed class FakePower : IPowerEvents
    {
        public event Action? Resumed;
        public bool Watched => Resumed != null;
        public void Wake() => Resumed?.Invoke();
    }

    /// <summary>Os processos que o gerente ve, e quantas vezes ele olhou.</summary>
    internal sealed class FakeProcesses
    {
        private volatile IReadOnlySet<string> _running = new HashSet<string>();
        public int Reads;

        public void Set(params string[] names) => _running = new HashSet<string>(names);

        public IReadOnlySet<string> Read()
        {
            Interlocked.Increment(ref Reads);
            return _running;
        }
    }

    /// <summary>Um gerente de plugins com tudo isolado numa pasta temporaria.</summary>
    internal sealed class PluginRig : IAsyncDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("droiddeck-plugins-").FullName;
        public FakePluginLauncher Launcher { get; } = new();
        public IPluginLauncher? RealLauncher { get; init; }
        public FakeNode Node { get; } = new();
        public INodeLocator? RealNode { get; init; }
        public FakeOpener Opener { get; } = new();
        public FakePower Power { get; } = new();
        public FakeProcesses Processes { get; } = new();
        public ConcurrentQueue<(string name, object payload)> Sent { get; } = new();
        public StreamDeckConfigService Profiles { get; private set; } = null!;
        public PluginManager Manager { get; private set; } = null!;
        public PluginManagerOptions Options { get; set; }
        public const string ProfileId = "p1";

        public PluginRig()
        {
            Options = new PluginManagerOptions
            {
                Tick = TimeSpan.FromMilliseconds(20),
                RestartDelays = new[] { 30, 30, 30 }.Select(ms => TimeSpan.FromMilliseconds(ms)).ToArray(),
                IdleStop = TimeSpan.FromMilliseconds(300),
                DrainQuiet = TimeSpan.FromMilliseconds(150),
                DrainMax = TimeSpan.FromSeconds(2),
                LookInterval = TimeSpan.FromMilliseconds(40),
                FeedbackInterval = TimeSpan.FromMilliseconds(200),
                SaveDelay = TimeSpan.FromMilliseconds(30),
                ReconcileDelay = TimeSpan.FromMilliseconds(10),
                AppPollInterval = TimeSpan.FromMilliseconds(30),
                RunningProcesses = Processes.Read,
                Power = Power,
            };
        }

        public static async Task<PluginRig> StartedAsync(bool enable = true, bool install = true)
        {
            var rig = new PluginRig();
            await rig.StartAsync();
            if (enable) await rig.Manager.SetEnabledAsync(true);
            if (install) await rig.InstallAsync();
            return rig;
        }

        /// <summary>Sobe (ou sobe de novo, como o DroidDeck reiniciado) em cima das mesmas pastas.</summary>
        public async Task StartAsync()
        {
            Profiles = new StreamDeckConfigService(NullLogger<StreamDeckConfigService>.Instance, Path.Combine(Root, "Roaming"));
            if (Profiles.GetProfile(ProfileId) == null)
                Profiles.SaveProfile(new DeckProfile { Id = ProfileId, Name = "Test", Rows = 3, Columns = 5 });
            Manager = new PluginManager(Profiles, NullLogger<PluginManager>.Instance,
                (name, payload) => { Sent.Enqueue((name, payload)); return Task.CompletedTask; },
                Options with { DataDir = Root }, RealLauncher ?? Launcher, RealNode ?? Node, Opener);
            await Manager.StartAsync(CancellationToken.None);
        }

        public Task StopAsync() => Manager.StopAsync(CancellationToken.None);

        public async Task<PluginInfo> InstallAsync(byte[]? package = null)
        {
            using var stream = new MemoryStream(package ?? PluginZip.Build());
            return await Manager.InstallAsync(stream);
        }

        public static DeckAction Action(string action, string plugin = PluginZip.Id) => new()
        {
            Type = "plugin",
            Parameters = new Dictionary<string, string> { ["plugin"] = plugin, ["action"] = action },
        };

        public static DeckButton Button(string id, string action = PluginZip.Counter, int row = 0, int column = 0, string? label = null) =>
            new() { Id = id, Row = row, Column = column, Label = label, Action = Action(action) };

        /// <summary>Grava o perfil com exatamente estes botoes (o que o configurador faz).</summary>
        public void Save(params DeckButton[] buttons) =>
            Profiles.SaveProfile(new DeckProfile { Id = ProfileId, Name = "Test", Buttons = buttons.ToList() });

        public void Press(string buttonId, string gesture = "tap", string profile = ProfileId) =>
            Manager.Press(buttonId, Profiles.GetProfile(profile)!.Buttons.First(b => b.Id == buttonId).ActionFor(gesture)!);

        public static string Context(string buttonId, string action = PluginZip.Counter, string slot = "tap") =>
            PluginDataStore.Context(buttonId, slot, PluginZip.Id, action);

        public PluginInfo Info => Manager.List().Single(p => p.Id == PluginZip.Id);

        public PluginLook? Look(string buttonId, string slot = "tap") =>
            Manager.GetState().Buttons.GetValueOrDefault(buttonId)?.GetValueOrDefault(slot);

        public string DataFile => Path.Combine(Root, "PluginData", PluginZip.Id + ".json");

        public string Logs => string.Join(Environment.NewLine, Manager.Logs(PluginZip.Id)?.lines ?? Array.Empty<string>());

        public async Task UntilAsync(Func<bool> condition, string what, int seconds = 10)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds),
                    "timeout waiting for " + what + Environment.NewLine + Logs + Environment.NewLine
                    + string.Join(Environment.NewLine, Launcher.Launched.SelectMany(p => p.Events())));
                await Task.Delay(15);
            }
        }

        /// <summary>Espera o plugin falso registrar e receber a tecla.</summary>
        public async Task<FakePlugin> AppearedAsync(string context)
        {
            await UntilAsync(() => Launcher.Launched.LastOrDefault() is { } p
                                   && p.Events("titleParametersDidChange").Contains("titleParametersDidChange:" + context),
                "willAppear " + context);
            return Launcher.Current;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Directory.Delete(Root, recursive: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(200);
                }
            }
        }
    }
}
