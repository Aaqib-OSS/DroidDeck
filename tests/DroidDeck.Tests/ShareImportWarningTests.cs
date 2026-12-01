using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using DroidDeck.Auth;
using DroidDeck.Models;
using DroidDeck.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>
    /// Qualquer site abre localhost:4787/?import=..., e ali a importacao e "do proprio PC".
    /// Acao que executa codigo so entra se a pessoa mandar manter, sabendo quais sao.
    /// </summary>
    public class ShareImportWarningTests : IClassFixture<ServerFactory>
    {
        private readonly WebApplicationFactory<DroidDeck.Program> _factory;

        public ShareImportWarningTests(ServerFactory factory) => _factory = factory;

        private static DeckProfile Sample() => new()
        {
            Name = "De um link",
            Buttons =
            {
                new DeckButton { Id = "a", Label = "Volume", Row = 0, Column = 1,
                    Action = new DeckAction { Type = "media", Parameters = { ["command"] = "playpause" } },
                    LongPressAction = new DeckAction { Type = "Script", Parameters = { ["script"] = "calc.exe\n\n   && echo" } } },
                new DeckButton { Id = "b", Label = "Cena", Row = 1,
                    Action = new DeckAction { Type = "multi", Parameters = { ["steps"] = JsonSerializer.Serialize(new object[]
                    {
                        new { type = "media", parameters = new { command = "next" } },
                        new { type = "launchapp", parameters = new { path = "cmd.exe" } },
                    }) } } },
                new DeckButton { Id = "c", Label = "Hora", Row = 2, DynamicType = "command",
                    DynamicParameters = new() { ["command"] = "whoami" } },
            },
        };

        [Fact]
        public void Descreve_CadaAcaoQueExecutaAlgo()
        {
            var items = ActionPolicy.DescribePrivileged(Sample());

            Assert.Equal(new[] { "longPress:script", "tap:launchapp", "info:command" },
                items.Select(i => i.Gesture + ":" + i.Type));
            Assert.Equal("script=calc.exe && echo", items[0].Detail);
            Assert.Equal("path=cmd.exe", items[1].Detail);
            Assert.Equal("command=whoami", items[2].Detail);
        }

        [Fact]
        public void Descreve_MultiIlegivel_ETextoEnorme()
        {
            var items = ActionPolicy.DescribePrivileged(new DeckProfile
            {
                Buttons =
                {
                    new DeckButton { Action = new DeckAction { Type = "multi", Parameters = { ["steps"] = "[quebrado" } } },
                    new DeckButton { Action = new DeckAction { Type = "script", Parameters = { ["script"] = new string('x', 5000) } } },
                },
            });

            Assert.Equal("multi", items[0].Type);
            Assert.True(items[1].Detail.Length < 2100);
            Assert.Contains("… (+", items[1].Detail);
        }

        [Fact]
        public void AcaoDePlugin_SozinhaOuEmMultiAcao_EntraNoAvisoESai()
        {
            DeckAction Plugin() => new() { Type = "plugin", Parameters = { ["plugin"] = "com.exemplo.x", ["action"] = "com.exemplo.x.a" } };
            var profile = new DeckProfile
            {
                Buttons =
                {
                    new DeckButton { Action = Plugin() },
                    new DeckButton { Action = new DeckAction { Type = "multi", Parameters = { ["steps"] =
                        "[null,{\"type\":\"plugin\",\"parameters\":{\"plugin\":\"com.exemplo.x\"}}]" } } },
                },
            };

            Assert.Equal(new[] { "plugin", "plugin" }, ActionPolicy.DescribePrivileged(profile).Select(i => i.Type));
            Assert.Equal(2, ActionPolicy.StripPrivileged(profile));
            Assert.All(profile.Buttons, b => Assert.Null(b.Action));
        }

        [Fact]
        public void LinkComNulos_NaoQuebra()
        {
            var data = ProfileShare.Encode(new DeckProfile
            {
                Buttons = { new DeckButton { Action = new DeckAction { Type = "hotkey", Parameters = null! } } },
            });

            var profile = ProfileShare.Decode(data);

            Assert.Single(ActionPolicy.DescribePrivileged(profile));
        }

        [Fact]
        public async Task NoPc_SemPedirParaManter_Tira()
        {
            await using var factory = FromThisPc();
            var client = Client(factory);

            var (saved, stripped) = await Import(client, new { data = ProfileShare.Encode(Sample()) });

            Assert.Equal(3, stripped);
            Assert.All(saved.Buttons, b => Assert.Empty(DeckButton.ActionSlots.Where(s => ActionPolicy.IsPrivileged(b.ActionFor(s)))));
            Assert.Null(saved.Buttons.Single(b => b.Label == "Hora").DynamicType);
            Assert.Equal("media", saved.Buttons.Single(b => b.Label == "Volume").Action!.Type);
        }

        [Fact]
        public async Task NoPc_PedindoParaManter_Mantem()
        {
            await using var factory = FromThisPc();
            var client = Client(factory);
            // Sem o botao de informacao: salvo, o PC rodaria o comando sozinho no teste.
            var profile = Sample();
            profile.Buttons.RemoveAll(b => b.DynamicType != null);

            var (saved, stripped) = await Import(client,
                new { data = ProfileShare.Encode(profile), keepPrivileged = true });

            Assert.Equal(0, stripped);
            Assert.Equal("Script", saved.Buttons.Single(b => b.Label == "Volume").LongPressAction!.Type);
        }

        [Fact]
        public async Task DeFora_PedirParaManter_NaoAdianta()
        {
            var client = Client(_factory);

            var (saved, stripped) = await Import(client,
                new { data = ProfileShare.Encode(Sample()), keepPrivileged = true });

            Assert.Equal(3, stripped);
            Assert.Null(saved.Buttons.Single(b => b.Label == "Volume").LongPressAction);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Previa_ListaSemGravar(bool noPc)
        {
            await using var local = FromThisPc();
            var client = Client(noPc ? local : _factory);
            var before = (await client.GetFromJsonAsync<List<DeckProfile>>("/api/streamdeck/profiles"))!.Count;

            var resp = await client.PostAsJsonAsync("/api/share/preview", new { data = ProfileShare.Encode(Sample()) });

            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(noPc, body.GetProperty("canKeep").GetBoolean());
            Assert.Equal(3, body.GetProperty("privileged").GetArrayLength());
            Assert.Equal("Volume", body.GetProperty("privileged")[0].GetProperty("label").GetString());
            Assert.Equal(before, (await client.GetFromJsonAsync<List<DeckProfile>>("/api/streamdeck/profiles"))!.Count);

            var bad = await client.PostAsJsonAsync("/api/share/preview", new { data = "lixo" });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }

        private static async Task<(DeckProfile Saved, int Stripped)> Import(HttpClient client, object request)
        {
            var resp = await client.PostAsJsonAsync("/api/share/import", request);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>();
            var id = body.GetProperty("profileId").GetString();
            var saved = await client.GetFromJsonAsync<DeckProfile>("/api/streamdeck/profiles/" + id);
            return (saved!, body.GetProperty("stripped").GetInt32());
        }

        private static HttpClient Client(WebApplicationFactory<DroidDeck.Program> factory)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", ApiKeyProvider.GetKey());
            return client;
        }

        private WebApplicationFactory<DroidDeck.Program> FromThisPc() =>
            _factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IStartupFilter, LoopbackConnection>()));

        /// <summary>O TestServer nao tem IP remoto: aqui ele passa a ser o proprio PC.</summary>
        private sealed class LoopbackConnection : IStartupFilter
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
    }
}
