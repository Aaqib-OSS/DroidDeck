using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DroidDeck.Auth;
using DroidDeck.Lib;
using DroidDeck.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DroidDeck.Tests
{
    internal static class ThemeSamples
    {
        public static JsonObject Json(string id = "rosa-noite", string name = "Rosa da noite") => new()
        {
            ["format"] = 1,
            ["id"] = id,
            ["name"] = name,
            ["colors"] = new JsonObject
            {
                ["accent"] = "#ff4081",
                ["background"] = "#12080F",
                ["surface"] = "#1F0F1A",
                ["tile"] = "#2A1523",
                ["outline"] = "#F8D7E6",
            },
            ["tileStyle"] = "frame",
        };

        public static byte[] Bytes(JsonNode json) => Encoding.UTF8.GetBytes(json.ToJsonString());
    }

    public class ThemeParseTests
    {
        private static ThemeDefinition Parse(JsonNode json) => ThemeService.Parse(ThemeSamples.Bytes(json));

        [Fact]
        public void LeIgnorandoCamposDesconhecidos_ENormalizaAsCores()
        {
            var json = ThemeSamples.Json();
            json["author"] = "alguem";
            json["colors"]!["glow"] = "qualquer coisa";
            var theme = Parse(json);

            Assert.Equal("rosa-noite", theme.Id);
            Assert.Equal("#FF4081", theme.Colors.Accent);
            Assert.Equal("frame", theme.TileStyle);
            Assert.Null(theme.Colors.Active);
            Assert.Null(theme.Colors.Foreground);
        }

        [Fact]
        public void CoresOpcionais_EArquivoComBom()
        {
            var json = ThemeSamples.Json();
            json["colors"]!["active"] = "#00aa55";
            json["colors"]!["foreground"] = "#FFEEDD";
            var bytes = Encoding.UTF8.GetPreamble().Concat(ThemeSamples.Bytes(json)).ToArray();

            var theme = ThemeService.Parse(bytes);
            Assert.Equal("#00AA55", theme.Colors.Active);
            Assert.Equal("#FFEEDD", theme.Colors.Foreground);
        }

        [Theory]
        [InlineData("format", null, "format")]
        [InlineData("format", "\"1\"", "format")]
        [InlineData("format", "0", "format")]
        [InlineData("format", "2", "versão mais nova")]
        [InlineData("id", null, "\"id\"")]
        [InlineData("id", "\"../../evil\"", "Id de tema inválido")]
        [InlineData("id", "\"a.b\"", "Id de tema inválido")]
        [InlineData("id", "\"Maiusculo\"", "Id de tema inválido")]
        [InlineData("id", "\"-a\"", "Id de tema inválido")]
        [InlineData("id", "\"neon\"", "reservado")]
        [InlineData("id", "\"com1\"", "reservado")]
        [InlineData("name", "\"  \"", "nome do tema")]
        [InlineData("name", "\"a\\nb\"", "nome do tema")]
        [InlineData("name", "12", "\"name\"")]
        [InlineData("tileStyle", "\"glass\"", "tileStyle")]
        [InlineData("tileStyle", null, "\"tileStyle\"")]
        [InlineData("colors", "[]", "\"colors\"")]
        public void CampoErrado_DizQual(string field, string? value, string expected)
        {
            var json = ThemeSamples.Json();
            if (value == null) json.Remove(field);
            else json[field] = JsonNode.Parse(value);

            var ex = Assert.Throws<LocalizedException>(() => Parse(json));
            Assert.Contains(expected, ex.Message);
        }

        [Theory]
        [InlineData("accent", null)]
        [InlineData("outline", null)]
        [InlineData("tile", "\"#FFF\"")]
        [InlineData("surface", "\"red\"")]
        [InlineData("background", "\"#12080F80\"")]
        [InlineData("active", "\"#GG0000\"")]
        [InlineData("foreground", "5")]
        public void CorErrada_DizQual(string color, string? value)
        {
            var json = ThemeSamples.Json();
            var colors = json["colors"]!.AsObject();
            if (value == null) colors.Remove(color);
            else colors[color] = JsonNode.Parse(value);

            var ex = Assert.Throws<LocalizedException>(() => Parse(json));
            Assert.Contains("colors." + color, ex.Message);
        }

        [Theory]
        [InlineData("")]
        [InlineData("isto não é json")]
        [InlineData("{\"format\":1,")]
        [InlineData("{\"format\":1,\"id\":\"\\ud800\"}")]
        public void NaoEJson(string text) =>
            Assert.Contains("JSON", Assert.Throws<LocalizedException>(
                () => ThemeService.Parse(Encoding.UTF8.GetBytes(text))).Message);

        [Fact]
        public void BytesQueNaoSaoUtf8() =>
            Assert.Throws<LocalizedException>(() => ThemeService.Parse(new byte[] { 0x7B, 0xFF, 0xFE, 0x7D }));

        [Fact]
        public void ArquivoGrandeDemais()
        {
            var json = ThemeSamples.Json();
            json["lixo"] = new string('a', ThemeService.MaxSize);
            Assert.Contains("grande demais", Assert.Throws<LocalizedException>(() => Parse(json)).Message);
        }

        [Theory]
        [InlineData("a", true)]
        [InlineData("meu_tema-2", true)]
        [InlineData("com10", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("..", false)]
        [InlineData("a/b", false)]
        [InlineData("a\\b", false)]
        [InlineData("c:x", false)]
        [InlineData("nul", false)]
        [InlineData("classico", false)]
        public void IdSeguroComoNomeDeArquivo(string? id, bool valid) =>
            Assert.Equal(valid, ThemeService.IsValidId(id));

        [Fact]
        public void IdsDosTemasDoApp_SaoOsMesmosDoDart()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DroidDeck", "DroidDeck.csproj")))
                dir = dir.Parent;
            var dart = File.ReadAllText(Path.Combine(dir!.FullName, "app", "lib", "core", "theme", "app_theme.dart"));
            var ids = Regex.Matches(dart, @"ThemePreset\(\s*id: '([^']+)'").Select(m => m.Groups[1].Value);

            Assert.Equal(ThemeService.BuiltInIds.OrderBy(x => x), ids.OrderBy(x => x));
        }
    }

    // Os testes abaixo gravam na mesma pasta de temas (e um deles enche o limite): em serie.
    [Collection("Themes")]
    public class ThemeStorageTests
    {
        private static ThemeService Service() => new(NullLogger<ThemeService>.Instance);

        private static ThemeDefinition Theme(string id, string name = "Tema") =>
            ThemeService.Parse(ThemeSamples.Bytes(ThemeSamples.Json(id, name)));

        private static string Directory_() => Path.Combine(AppPaths.RoamingDir, "Themes");

        [Fact]
        public void GravaSubstituiEExclui_NaPastaDeDados()
        {
            Assert.NotNull(Environment.GetEnvironmentVariable(AppPaths.DataDirEnvVar));
            var service = Service();

            service.Save(Theme("st-um", "Um"));
            service.Save(Theme("st-um", "Um de novo"));

            Assert.True(File.Exists(Path.Combine(Directory_(), "st-um.json")));
            Assert.Equal("Um de novo", Assert.Single(Service().List(), t => t.Id == "st-um").Name);
            Assert.True(service.Delete("st-um"));
            Assert.False(service.Delete("st-um"));
            Assert.DoesNotContain(service.List(), t => t.Id == "st-um");
        }

        [Fact]
        public void IdPerigoso_NaoGravaNemApagaForaDaPasta()
        {
            var service = Service();
            var outside = Path.Combine(AppPaths.RoamingDir, "st-fora.json");
            File.WriteAllText(outside, "{}");
            var theme = Theme("st-ok");
            theme.Id = "../st-fora";

            Assert.Throws<ArgumentException>(() => service.Save(theme));
            Assert.False(service.Delete("../st-fora"));
            Assert.Equal("{}", File.ReadAllText(outside));
            File.Delete(outside);
        }

        [Fact]
        public void ArquivoInvalidoNaPasta_FicaDeFora()
        {
            System.IO.Directory.CreateDirectory(Directory_());
            var broken = Path.Combine(Directory_(), "st-quebrado.json");
            var renamed = Path.Combine(Directory_(), "st-outro-nome.json");
            File.WriteAllText(broken, "{");
            File.WriteAllBytes(renamed, ThemeSamples.Bytes(ThemeSamples.Json("st-id-diferente")));
            try
            {
                Assert.DoesNotContain(Service().List(), t => t.Id.StartsWith("st-id") || t.Id.StartsWith("st-quebrado"));
            }
            finally
            {
                File.Delete(broken);
                File.Delete(renamed);
            }
        }

        [Fact]
        public void Limite_BarraTemaNovo_MasNaoASubstituicao()
        {
            var service = Service();
            var added = new List<string>();
            try
            {
                for (var i = service.List().Count; i < ThemeService.MaxThemes; i++)
                {
                    service.Save(Theme($"st-limite-{i}"));
                    added.Add($"st-limite-{i}");
                }
                Assert.Throws<LocalizedException>(() => service.Save(Theme("st-a-mais")));
                service.Save(Theme(added[0], "Atualizado"));
            }
            finally
            {
                foreach (var id in added) service.Delete(id);
            }
        }

        [Fact]
        public void BackupLevaOsTemas_EIgnoraOsInvalidos()
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                Entry(zip, "manifest.json", "{\"format\":1,\"app\":\"DroidDeck\"}");
                Entry(zip, "themes/st-bk.json", ThemeSamples.Json("st-bk").ToJsonString());
                Entry(zip, "themes/x.json", ThemeSamples.Json("../../evil").ToJsonString());
                Entry(zip, "themes/grande.json", new string(' ', ThemeService.MaxSize * 4));
            }

            Assert.Equal("st-bk", Assert.Single(BackupService.ReadThemes(new MemoryStream(ms.ToArray()))).Id);
        }

        private static void Entry(ZipArchive zip, string name, string content)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(content);
        }
    }

    [Collection("Themes")]
    public class ThemeEndpointTests : IClassFixture<WebApplicationFactory<DroidDeck.Program>>
    {
        private readonly WebApplicationFactory<DroidDeck.Program> _factory;

        public ThemeEndpointTests(WebApplicationFactory<DroidDeck.Program> factory) => _factory = factory;

        private HttpClient Client(string language = "pt-BR")
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", ApiKeyProvider.GetKey());
            client.DefaultRequestHeaders.Add("Accept-Language", language);
            return client;
        }

        private static Task<HttpResponseMessage> Import(HttpClient client, byte[] bytes) =>
            client.PostAsync("/api/themes", new ByteArrayContent(bytes));

        [Fact]
        public async Task SemChave_401()
        {
            var client = _factory.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/themes")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await Import(client, ThemeSamples.Bytes(ThemeSamples.Json("ep-anon")))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/api/themes/ep-anon")).StatusCode);
        }

        [Fact]
        public async Task ImportaListaEExclui()
        {
            var client = Client();
            var imported = await Import(client, ThemeSamples.Bytes(ThemeSamples.Json("ep-um", "Um")));
            Assert.Equal(HttpStatusCode.OK, imported.StatusCode);

            var theme = (await client.GetFromJsonAsync<JsonArray>("/api/themes"))!
                .Single(t => (string?)t!["id"] == "ep-um")!;
            Assert.Equal(1, (int)theme["format"]!);
            Assert.Equal("frame", (string?)theme["tileStyle"]);
            Assert.Equal("#FF4081", (string?)theme["colors"]!["accent"]);
            // Opcionais ausentes nao viram null no JSON que o app le.
            Assert.False(theme["colors"]!.AsObject().ContainsKey("active"));

            Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync("/api/themes/ep-um")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/themes/ep-um")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/themes/neon")).StatusCode);
        }

        [Fact]
        public async Task Erro_VemNoIdiomaDoPedido()
        {
            var response = await Import(Client("en"), ThemeSamples.Bytes(ThemeSamples.Json("neon")));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"];
            Assert.Equal("The id \"neon\" is reserved. Pick another one.", error);
        }

        [Fact]
        public async Task CorpoEnorme_400()
        {
            var response = await Import(Client(), new byte[ThemeService.MaxSize * 8]);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("16 KB", (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"]);
        }

        [Fact]
        public async Task Backup_ExportaERestauraOTema()
        {
            var client = Client();
            await Import(client, ThemeSamples.Bytes(ThemeSamples.Json("ep-backup", "Do backup")));
            var backup = await client.GetByteArrayAsync("/api/backup");
            using (var zip = new ZipArchive(new MemoryStream(backup)))
                Assert.NotNull(zip.GetEntry("themes/ep-backup.json"));

            await client.DeleteAsync("/api/themes/ep-backup");
            var restored = await client.PostAsync("/api/backup", new ByteArrayContent(backup));

            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            Assert.True((int)(await restored.Content.ReadFromJsonAsync<JsonObject>())!["themes"]! >= 1);
            Assert.Contains((await client.GetFromJsonAsync<JsonArray>("/api/themes"))!,
                t => (string?)t!["id"] == "ep-backup");
            await client.DeleteAsync("/api/themes/ep-backup");
        }
    }
}
