using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DroidDeck.Plugins;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>So roda com o Node do PC; sem ele aparece como ignorado.</summary>
    public sealed class NodeFactAttribute : FactAttribute
    {
        public static readonly NodeInstall? Node = new SystemNodeLocator().Locate();

        public NodeFactAttribute()
        {
            if (Node == null) Skip = "Node.js not found";
        }
    }

    /// <summary>
    /// O script de compatibilidade de verdade, rodando no Node com uma janela e um WebSocket
    /// de mentira (que so anota o que recebeu).
    /// </summary>
    public class PluginInspectorShimTests
    {
        private const string Harness = """
            "use strict";
            const vm = require("vm");
            class FakeSocket {
              constructor(url, protocols) { this.url = String(url); this.protocols = protocols; this.args = arguments.length; this.readyState = 1; this.sent = []; }
              send(data) { this.sent.push(data); }
            }
            FakeSocket.OPEN = 1;
            const context = vm.createContext({
              URL, WebSocket: FakeSocket, Element: class {}, addEventListener() {},
              location: { port: "51000", host: "127.0.0.1:51000" },
              document: { baseURI: "http://127.0.0.1:51000/pi/AB/ui/pi.html", cookie: "" }
            });
            vm.runInContext("var window = globalThis;", context);
            vm.runInContext(INPUT.shim, context);
            context.addresses = INPUT.addresses;
            console.log(vm.runInContext(`(function () {
              var urls = addresses.map(function (a) { return new WebSocket(a).url; });
              var page = new WebSocket("ws://localhost:51000", ["a", "b"]);
              var plain = new WebSocket("ws://localhost:51000");
              class Mine extends WebSocket { hello() { return "oi"; } }
              var mine = new Mine("ws://localhost:51000/x");
              page.send(JSON.stringify({ event: "registerPropertyInspector", uuid: "s" }));
              var opened = ["https://example.invalid/a", "file:///c:/x", "javascript:alert(1)", "relative.html", "", undefined]
                .map(function (u) { return window.open(u); });
              return JSON.stringify({
                urls: urls, protocols: page.protocols, args: [page.args, plain.args], open: WebSocket.OPEN,
                instance: page instanceof WebSocket, subclass: [mine instanceof Mine, mine instanceof WebSocket, mine.hello(), mine.url],
                returned: opened, sent: page.sent.slice(1), others: plain.sent.length
              });
            })()`, context));
            """;

        private static async Task<JsonNode> RunAsync(IEnumerable<string> addresses)
        {
            var input = new JsonObject
            {
                ["shim"] = PluginInspectorShim.Script,
                ["addresses"] = new JsonArray(addresses.Select(a => (JsonNode)a!).ToArray()),
            };
            var start = new ProcessStartInfo(NodeFactAttribute.Node!.Path, "-")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            using var node = Process.Start(start)!;
            var output = node.StandardOutput.ReadToEndAsync();
            var errors = node.StandardError.ReadToEndAsync();
            await node.StandardInput.WriteAsync("const INPUT = " + input.ToJsonString() + ";\n" + Harness);
            node.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await node.WaitForExitAsync(timeout.Token);
            Assert.True(node.ExitCode == 0, await errors);
            return JsonNode.Parse(await output)!;
        }

        [NodeFact]
        public async Task WebSocketPorLocalhost_SoNaPortaDestaTelaVira127()
        {
            var rewritten = new Dictionary<string, string>
            {
                ["ws://localhost:51000"] = "ws://127.0.0.1:51000/",
                ["ws://LOCALHOST:51000/a/b?c=1"] = "ws://127.0.0.1:51000/a/b?c=1",
            };
            // Chegam ao navegador como a pagina escreveu, e a politica decide (barra tudo).
            var untouched = new[]
            {
                "ws://localhost:51001", "ws://localhost", "ws://localhost:4787", "wss://localhost:51000",
                "ws://localhost.evil.example:51000", "ws://evil.localhost:51000", "ws://localhost.:51000",
                "ws://[::1]:51000", "ws://user@localhost:51000", "ws://:senha@localhost:51000",
                "ws://localhost:51000@evil.example", "ws://localhost@evil.example:51000",
                "ws://127.0.0.1:51000", "ws://evil.example:51000/localhost:51000", "nao e url", "/relativo",
            };

            var result = await RunAsync(rewritten.Keys.Concat(untouched));

            Assert.Equal(rewritten.Values.Concat(untouched),
                result["urls"]!.AsArray().Select(u => (string)u!));
        }

        [NodeFact]
        public async Task WebSocketContinuaIgual_EWindowOpenSaiPeloSocketRegistrado()
        {
            var result = await RunAsync(Array.Empty<string>());

            Assert.Equal("[\"a\",\"b\"]", result["protocols"]!.ToJsonString());
            // Sem protocolos, o construtor recebe so o endereco.
            Assert.Equal("[2,1]", result["args"]!.ToJsonString());
            Assert.Equal(1, (int)result["open"]!);
            Assert.True((bool)result["instance"]!);
            Assert.Equal("[true,true,\"oi\",\"ws://127.0.0.1:51000/x\"]", result["subclass"]!.ToJsonString());
            Assert.Equal("[null,null,null,null,null,null]", result["returned"]!.ToJsonString());
            // Dos seis, so o https (o relativo e o proprio servidor da tela).
            Assert.Equal("{\"event\":\"openUrl\",\"payload\":{\"url\":\"https://example.invalid/a\"}}",
                (string?)Assert.Single(result["sent"]!.AsArray()));
            Assert.Equal(0, (int)result["others"]!);
        }
    }
}
