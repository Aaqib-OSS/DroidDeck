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
using System.Threading.Tasks;
using DroidDeck.Auth;
using DroidDeck.Lib;
using DroidDeck.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>Pacotes sinteticos: nenhum icone de terceiros entra no repositorio.</summary>
    internal static class PackSamples
    {
        /// <summary>So o cabecalho de um PNG: e o que o PC confere.</summary>
        public static byte[] Png(int width = 144, int height = 144, int length = 33)
        {
            var data = new byte[Math.Max(length, 33)];
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }
                .CopyTo(data, 0);
            for (var i = 0; i < 4; i++)
            {
                data[16 + i] = (byte)(width >> (24 - 8 * i));
                data[20 + i] = (byte)(height >> (24 - 8 * i));
            }
            return data;
        }

        public const string Svg =
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M0 0h24v24H0z\"/></svg>";

        public static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

        public static string Manifest(string name = "Pacote de teste", string author = "Autora") =>
            new JsonObject
            {
                ["Name"] = name,
                ["Author"] = author,
                ["Version"] = "1.0.0",
                ["Description"] = "So para teste",
                ["URL"] = "https://example.com",
                ["Icon"] = "icon.svg",
                ["License"] = "license.txt",
            }.ToJsonString();

        public static string IconList(params string[] paths) =>
            new JsonArray(paths.Select(p => (JsonNode)new JsonObject
            {
                ["path"] = p,
                ["name"] = Path.GetFileNameWithoutExtension(p),
                ["tags"] = new JsonArray("teste"),
            }).ToArray()).ToJsonString();

        public static byte[] Zip(IEnumerable<(string name, byte[] data)> entries)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, data) in entries)
                {
                    using var s = zip.CreateEntry(name).Open();
                    s.Write(data);
                }
            }
            return ms.ToArray();
        }

        /// <summary>Um pacote completo; cada icone e (caminho no icons.json, conteudo).</summary>
        public static byte[] Pack(string name = "Pacote de teste", string root = "com.teste.pacote.sdIconPack/",
            string? license = "Licenca de teste", params (string path, byte[] data)[] icons)
        {
            if (icons.Length == 0) icons = new[] { ("a.png", Png()), ("b.svg", Text(Svg)) };
            var entries = new List<(string, byte[])>
            {
                (root + "manifest.json", Text(Manifest(name))),
                (root + "icons.json", Text(IconList(icons.Select(i => i.path).ToArray()))),
            };
            if (license != null) entries.Add((root + "license.txt", Text(license)));
            entries.AddRange(icons.Select(i => (root + "icons/" + i.path, i.data)));
            return Zip(entries);
        }
    }

    public class IconPackImageTests
    {
        private static string? Sanitized(string svg) =>
            IconPackImages.SanitizeSvg(PackSamples.Text(svg)) is { } b ? Encoding.UTF8.GetString(b) : null;

        private static string Wrap(string inner) =>
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\">" + inner + "</svg>";

        [Fact]
        public void Raster_TipoETamanhoPeloCabecalho()
        {
            Assert.Equal(("png", 300, 200), IconPackImages.ReadRaster(PackSamples.Png(300, 200)));

            var gif = PackSamples.Text("GIF89a\u0002\0\u0003\0\0\0\0");
            Assert.Equal(("gif", 2, 3), IconPackImages.ReadRaster(gif));

            // SOI, um APP0 de 4 bytes e o SOF0 (altura 3, largura 2).
            var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0, 3, 0, 2, 1, 1, 0x11, 0 };
            Assert.Equal(("jpg", 2, 3), IconPackImages.ReadRaster(jpg));

            static byte[] Webp(string chunk, params (int at, byte value)[] bytes)
            {
                var d = new byte[30];
                Encoding.ASCII.GetBytes("RIFF").CopyTo(d, 0);
                Encoding.ASCII.GetBytes("WEBP" + chunk).CopyTo(d, 8);
                foreach (var (at, value) in bytes) d[at] = value;
                return d;
            }
            Assert.Equal(("webp", 144, 100), IconPackImages.ReadRaster(Webp("VP8X", (24, 143), (27, 99))));
            Assert.Equal(("webp", 144, 100), IconPackImages.ReadRaster(
                Webp("VP8 ", (23, 0x9D), (24, 0x01), (25, 0x2A), (26, 144), (28, 100))));
            // 14 bits de (largura - 1) e 14 de (altura - 1).
            Assert.Equal(("webp", 2, 3), IconPackImages.ReadRaster(Webp("VP8L", (20, 0x2F), (21, 1), (22, 0x80))));
        }

        [Theory]
        [InlineData("")]
        [InlineData("<html><script>alert(1)</script></html>")]
        [InlineData("MZ\u0090\0 um executavel renomeado para png, com bytes bastantes")]
        [InlineData("RIFF....WAVEfmt 000000000000000000")]
        public void Raster_RecusaOutroConteudo(string content) =>
            Assert.Null(IconPackImages.ReadRaster(PackSamples.Text(content)));

        [Fact]
        public void Svg_Simples_Passa_SemDoctypeNemInstrucoes()
        {
            var svg = "<?xml version=\"1.0\"?><?xml-stylesheet href=\"http://evil.example/x.css\"?>" +
                      "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://evil.example/svg.dtd\">" +
                      Wrap("<defs><linearGradient id=\"g\"/><path id=\"p\" d=\"M0 0\"/></defs>" +
                           "<?php x?><rect fill=\"url(#g)\" style=\"stroke: url('#g')\"/><use xlink:href=\"#p\"/>" +
                           "<style>.a{fill:#fff}</style><image href=\"data:image/png;base64,AAAA\"/>");

            var result = Sanitized(svg)!;

            Assert.Contains("url(#g)", result);
            Assert.DoesNotContain("evil.example", result);
            Assert.DoesNotContain("DOCTYPE", result);
            Assert.DoesNotContain("<?", result);
        }

        [Theory]
        [InlineData("<script>alert(1)</script>")]
        [InlineData("<g><SCRIPT href=\"#a\"/></g>")]
        [InlineData("<h:script xmlns:h=\"http://www.w3.org/1999/xhtml\">x()</h:script>")]
        [InlineData("<h:img xmlns:h=\"http://www.w3.org/1999/xhtml\"/>")]
        [InlineData("<rect onclick=\"x()\"/>")]
        [InlineData("<rect ONLOAD=\"x()\"/>")]
        [InlineData("<foreignObject/>")]
        [InlineData("<iframe/>")]
        [InlineData("<a href=\"javascript:alert(1)\"/>")]
        [InlineData("<a xlink:href=\"https://evil.example\"/>")]
        [InlineData("<image href=\"https://evil.example/pixel.png\"/>")]
        [InlineData("<image xlink:href=\"//evil.example/pixel.png\"/>")]
        [InlineData("<image href=\"file:///c:/windows/win.ini\"/>")]
        [InlineData("<image href=\"data:image/svg+xml;base64,PHN2Zy8+\"/>")]
        [InlineData("<use href=\"outro.svg#a\"/>")]
        [InlineData("<rect fill=\"url(https://evil.example/a.svg#g)\"/>")]
        [InlineData("<rect style=\"background: URL( 'http://evil.example' )\"/>")]
        [InlineData("<rect style=\"fill: u\\72l(http://evil.example)\"/>")]
        [InlineData("<style>@import 'http://evil.example/a.css';</style>")]
        [InlineData("<style>rect{fill:url(http://evil.example)}</style>")]
        [InlineData("<style>rect{background:image-set(\"http://evil.example\" 1x)}</style>")]
        [InlineData("<set attributeName=\"xlink:href\" to=\"#a\"/>")]
        [InlineData("<g xml:base=\"http://evil.example/\"/>")]
        // Referencias encadeadas multiplicam o desenho.
        [InlineData("<g id=\"a\"><path d=\"M0 0\"/></g><g id=\"b\"><use href=\"#a\"/><use href=\"#a\"/></g><use href=\"#b\"/>")]
        [InlineData("<g id=\"a\"><use href=\"#a\"/></g>")]
        [InlineData("<mask id=\"a\"/><mask id=\"b\"><rect mask=\"url(#a)\"/></mask>")]
        public void Svg_Perigoso_Recusado(string inner) => Assert.Null(Sanitized(Wrap(inner)));

        [Theory]
        [InlineData("nao e xml")]
        [InlineData("<html/>")]
        [InlineData("<svg xmlns=\"http://www.w3.org/1999/xhtml\"/>")]
        [InlineData("<svg><g></svg>")]
        [InlineData("<!DOCTYPE svg [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;\">]><svg>&b;</svg>")]
        [InlineData("<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///c:/windows/win.ini\">]><svg>&x;</svg>")]
        public void Svg_Invalido_Recusado(string svg) => Assert.Null(Sanitized(svg));

        [Theory]
        [InlineData("/*", "")]
        [InlineData(" ", "url(")]
        [InlineData("url( ", "")]
        public void Svg_FeitoParaTravarOLeitor_TerminaLogo(string repeated, string prefix)
        {
            var css = prefix + string.Concat(Enumerable.Repeat(repeated, 500_000 / repeated.Length));
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Sanitized(Wrap("<style>" + css + "</style>"));

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        }

        [Fact]
        public void Svg_ComElementosOuNiveisDemais_Recusado()
        {
            Assert.Null(Sanitized(Wrap(string.Concat(Enumerable.Repeat("<g/>", IconPackImages.MaxSvgElements)))));
            var deep = IconPackImages.MaxSvgDepth + 1;
            Assert.Null(Sanitized(Wrap(string.Concat(Enumerable.Repeat("<g>", deep)) +
                                       string.Concat(Enumerable.Repeat("</g>", deep)))));
        }
    }

    public sealed class IconPackServiceTests : IDisposable
    {
        private readonly string _directory;

        public IconPackServiceTests()
        {
            Assert.NotNull(Environment.GetEnvironmentVariable(AppPaths.DataDirEnvVar));
            _directory = Path.Combine(AppPaths.RoamingDir, "icon-pack-tests", Guid.NewGuid().ToString("N"));
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }

        private IconPackService Service(IconPackLimits? limits = null) =>
            new(NullLogger<IconPackService>.Instance, limits ?? new IconPackLimits(), _directory);

        private static IconPackSummary Import(IconPackService service, byte[] zip) =>
            service.Import(new MemoryStream(zip));

        private string Refused(byte[] zip, IconPackLimits? limits = null)
        {
            var ex = Assert.Throws<LocalizedException>(() => Import(Service(limits), zip));
            // Nada fica pela metade.
            Assert.Empty(Directory.Exists(_directory)
                ? Directory.GetFileSystemEntries(_directory)
                : Array.Empty<string>());
            return ex.Message;
        }

        [Theory]
        [InlineData("com.teste.pacote.sdIconPack/")]
        [InlineData("")]
        public void Importa_ComOuSemAPasta_EGravaComNomesProprios(string root)
        {
            var info = Import(Service(), PackSamples.Pack(root: root));

            Assert.Equal("Pacote de teste", info.Name);
            Assert.Equal("Autora", info.Author);
            Assert.Equal("1.0.0", info.Version);
            Assert.True(info.HasLicense);
            Assert.Equal(2, info.Count);
            Assert.Equal(0, info.Skipped.Total());
            Assert.True(IconPackService.IsValidId(info.Id));
            Assert.StartsWith("pacote-de-teste-", info.Id);
            Assert.Equal(new[] { "0.png", "1.svg" },
                Directory.GetFiles(Path.Combine(_directory, info.Id, "icons")).Select(Path.GetFileName).OrderBy(x => x));

            // Outra instancia (o PC reiniciado) le do disco.
            var again = Service();
            Assert.Equal(info.Id, Assert.Single(again.List()).Id);
            Assert.Equal("Licenca de teste", again.License(info.Id));
            Assert.Equal("image/png", again.Image(info.Id, 0)!.Value.contentType);
            Assert.Equal("image/svg+xml", again.Image(info.Id, 1)!.Value.contentType);
            Assert.Null(again.Image(info.Id, 2));
            Assert.Null(again.Image(info.Id, -1));
        }

        [Fact]
        public void IconesRuins_FicamDeFora_EContam()
        {
            var big = PackSamples.Png(length: 2000);
            var zip = PackSamples.Zip(new (string, byte[])[]
            {
                ("manifest.json", PackSamples.Text(PackSamples.Manifest())),
                ("icons.json", PackSamples.Text(PackSamples.IconList(
                    "bom.png", "pasta/bom2.jpg", "grande.png", "pixels.png", "mau.svg", "falso.png", "video.mp4",
                    "sumido.png", "bom.png", "../manifest.json", "/etc/a.png", "C:/a.png", "a/../../manifest.json",
                    "..\\fora.png", ""))),
                ("icons/bom.png", PackSamples.Png()),
                // A extensao nao manda: o conteudo e um PNG.
                ("icons/pasta/bom2.jpg", PackSamples.Png()),
                ("icons/grande.png", big),
                ("icons/pixels.png", PackSamples.Png(20_000, 20_000)),
                ("icons/mau.svg", PackSamples.Text("<svg><script>x()</script></svg>")),
                ("icons/falso.png", PackSamples.Text("<html><script>alert(1)</script></html>")),
                ("icons/video.mp4", new byte[10]),
                ("fora.png", PackSamples.Png()),
            });

            var info = Import(Service(new IconPackLimits { IconBytes = 1000 }), zip);

            Assert.Equal(2, info.Count);
            Assert.Equal(1, info.Skipped.Unsupported);
            Assert.Equal(2, info.Skipped.TooLarge);
            Assert.Equal(1, info.Skipped.Unsafe);
            // falso, sumido, repetido, cinco caminhos que saem de icons/ e o vazio.
            Assert.Equal(9, info.Skipped.Invalid);
            Assert.Equal(new[] { "png", "png" },
                Service().Search(info.Id, null, 0, 10)!.Items.Select(i => i.Type));
        }

        [Theory]
        [InlineData("../fora.txt")]
        [InlineData("x.sdIconPack/../../fora.txt")]
        [InlineData("..\\fora.txt")]
        [InlineData("/etc/passwd")]
        [InlineData("C:\\Windows\\fora.txt")]
        [InlineData("\\\\servidor\\share\\fora.txt")]
        public void EntradaQueSairiaDaPasta_RecusaOArquivo(string name)
        {
            var zip = PackSamples.Zip(new (string, byte[])[]
            {
                ("manifest.json", PackSamples.Text(PackSamples.Manifest())),
                ("icons.json", PackSamples.Text(PackSamples.IconList("a.png"))),
                ("icons/a.png", PackSamples.Png()),
                (name, PackSamples.Text("x")),
            });

            Assert.Contains("caminhos inválidos", Refused(zip));
            Assert.False(File.Exists(Path.Combine(_directory, "..", "fora.txt")));
        }

        [Theory]
        [InlineData("isto nao e um zip")]
        [InlineData("")]
        // Um pacote protegido que nao e um zip comum: nem tentamos.
        [InlineData("ELGATO\u0001\u0002 conteudo cifrado")]
        public void NaoEZip(string content) =>
            Assert.Contains("protegidos ou criptografados", Refused(PackSamples.Text(content)));

        [Fact]
        public void ZipCortado_Recusado() =>
            Assert.Contains("pacote de ícones válido", Refused(PackSamples.Pack()[..100]));

        [Theory]
        [InlineData(1, 8)]
        [InlineData(0, 99)]
        public void EntradaCriptografada_DizQueEProtegido(int flags, int method)
        {
            var zip = PackSamples.Pack();
            for (var i = 0; i < zip.Length - 12; i++)
            {
                if (BitConverter.ToUInt32(zip, i) != 0x02014B50) continue;
                zip[i + 8] |= (byte)flags;
                zip[i + 10] = (byte)method;
            }
            Assert.Contains("protegido (criptografado)", Refused(zip));
        }

        [Fact]
        public void ArquivoMaiorQueOLimite() =>
            Assert.Contains("grande demais",
                Refused(PackSamples.Pack(), new IconPackLimits { ArchiveBytes = 100 }));

        [Fact]
        public void EntradasDemais_ContandoAsNaoUsadas()
        {
            var zip = PackSamples.Zip(Enumerable.Range(0, 50).Select(i => ($"lixo/{i}", Array.Empty<byte>())));
            Assert.Contains("arquivos demais", Refused(zip, new IconPackLimits { Entries = 20 }));
        }

        [Fact]
        public void IconesDemais() =>
            Assert.Contains("ícones demais", Refused(PackSamples.Pack(), new IconPackLimits { Icons = 1 }));

        [Fact]
        public void BombaZip_OTotalEContadoNaLeitura()
        {
            // 40 x 100 KB de zeros: poucos KB no zip, 4 MB para fora.
            var icons = Enumerable.Range(0, 40).Select(i => ($"{i}.png", PackSamples.Png(length: 100_000))).ToArray();
            var zip = PackSamples.Pack(icons: icons);
            Assert.True(zip.Length < 100_000);

            Assert.Contains("descompactado", Refused(zip, new IconPackLimits { TotalBytes = 1_000_000 }));
        }

        [Fact]
        public void TamanhoMentidoNoCabecalho_NaoPassaDoLimite()
        {
            var zip = PackSamples.Pack(icons: new[] { ("ok.png", PackSamples.Png()), ("a.png", PackSamples.Png(length: 50_000)) });
            // Diz que cada entrada de 50000 bytes tem 40.
            var patched = 0;
            for (var i = 0; i <= zip.Length - 4; i++)
                if (BitConverter.ToUInt32(zip, i) == 50_000)
                {
                    BitConverter.GetBytes(40u).CopyTo(zip, i);
                    patched++;
                }
            Assert.True(patched > 0);

            var info = Import(Service(new IconPackLimits { IconBytes = 1000 }), zip);

            // Seja qual for o motivo, o que foi para o disco respeita o limite.
            Assert.All(Directory.GetFiles(Path.Combine(_directory, info.Id, "icons")),
                f => Assert.True(new FileInfo(f).Length <= 1000));
        }

        [Theory]
        [InlineData("manifest.json", "{", "não é um JSON válido")]
        [InlineData("manifest.json", "[]", "não é um JSON válido")]
        [InlineData("manifest.json", "{\"Author\":\"x\"}", "\"Name\"")]
        [InlineData("manifest.json", "{\"Name\":\"\\ud800\"}", "\"Name\"")]
        [InlineData("manifest.json", "{\"\\ud800\":1}", "pacote de ícones válido")]
        [InlineData("icons.json", "nada", "não é um JSON válido")]
        [InlineData("icons.json", "{}", "não é um JSON válido")]
        [InlineData("icons.json", "[]", "Nenhum ícone")]
        [InlineData("icons.json", "[1, null, {\"path\": 3}]", "Nenhum ícone")]
        public void JsonRuim(string file, string content, string expected)
        {
            var files = new Dictionary<string, byte[]>
            {
                ["manifest.json"] = PackSamples.Text(PackSamples.Manifest()),
                ["icons.json"] = PackSamples.Text(PackSamples.IconList("a.png")),
                ["icons/a.png"] = PackSamples.Png(),
            };
            files[file] = PackSamples.Text(content);

            Assert.Contains(expected, Refused(PackSamples.Zip(files.Select(f => (f.Key, f.Value)))));
        }

        [Fact]
        public void SemManifesto_OuComDoisPacotes()
        {
            Assert.Contains("faltam o manifest.json",
                Refused(PackSamples.Zip(new (string, byte[])[] { ("icons/a.png", PackSamples.Png()) })));
            // So a raiz e uma pasta .sdIconPack contam.
            Assert.Contains("faltam o manifest.json", Refused(PackSamples.Pack(root: "outra-pasta/")));

            using var two = new MemoryStream();
            using (var zip = new ZipArchive(two, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var root in new[] { "a.sdIconPack/", "b.sdIconPack/" })
                foreach (var file in new[] { "manifest.json", "icons.json" })
                    zip.CreateEntry(root + file);
            Assert.Contains("mais de um pacote", Refused(two.ToArray()));
        }

        [Fact]
        public void MesmoNomeEAutor_Substitui_EOLimiteNaoBarraASubstituicao()
        {
            var service = Service(new IconPackLimits { Packs = 1 });
            var first = Import(service, PackSamples.Pack());
            Assert.Equal(2, service.Search(first.Id, null, 0, 10)!.Total);

            var second = Import(service, PackSamples.Pack(license: null, icons: new[] { ("c.png", PackSamples.Png()) }));

            Assert.Equal(first.Id, second.Id);
            Assert.Equal(1, Assert.Single(service.List()).Count);
            Assert.Equal("c", Assert.Single(service.Search(second.Id, null, 0, 10)!.Items).Name);
            Assert.False(second.HasLicense);
            Assert.Null(service.License(second.Id));
            Assert.Contains("Limite de 1", Assert.Throws<LocalizedException>(
                () => Import(service, PackSamples.Pack("Outro"))).Message);
            Assert.Equal(first.Id, Assert.Single(Directory.GetDirectories(_directory).Select(Path.GetFileName)));
        }

        [Fact]
        public void SubstituicaoRecusada_MantemOInstalado()
        {
            var service = Service();
            var info = Import(service, PackSamples.Pack());

            Assert.Throws<LocalizedException>(() =>
                Import(service, PackSamples.Pack(icons: new[] { ("x.exe", new byte[4]) })));

            Assert.Equal(2, service.Search(info.Id, null, 0, 10)!.Total);
        }

        [Fact]
        public void LicencaGrande_ECortada()
        {
            var service = Service(new IconPackLimits { LicenseBytes = 100 });
            var info = Import(service, PackSamples.Pack(license: new string('a', 5000)));

            Assert.Equal(100, service.License(info.Id)!.Length);
        }

        [Fact]
        public void BuscaPorNomeEEtiqueta_EmPaginas()
        {
            var icons = Enumerable.Range(0, 450)
                .Select(i => ($"{(i % 2 == 0 ? "gato" : "cao")} {i:000}.png", PackSamples.Png())).ToArray();
            var service = Service();
            var id = Import(service, PackSamples.Pack(icons: icons)).Id;

            var page = service.Search(id, null, 200, 100)!;
            Assert.Equal(450, page.Total);
            Assert.Equal(200, page.Offset);
            Assert.Equal(Enumerable.Range(200, 100), page.Items.Select(i => i.Index));
            // O pedido nao escolhe quantos vem.
            Assert.Equal(IconPackService.MaxPageSize, service.Search(id, null, 0, 100_000)!.Items.Count);
            Assert.Single(service.Search(id, null, -5, -5)!.Items);
            Assert.Empty(service.Search(id, null, 9999, 10)!.Items);

            Assert.Equal(225, service.Search(id, "GATO", 0, 10)!.Total);
            Assert.Equal(450, service.Search(id, "teste", 0, 10)!.Total);
            var one = service.Search(id, "  cao   007 ", 0, 10)!;
            Assert.Equal(7, Assert.Single(one.Items).Index);
        }

        [Theory]
        [InlineData("..")]
        [InlineData("../x-0123abcd")]
        [InlineData("con")]
        [InlineData("a-0123ABCD")]
        [InlineData("a-0123abcd\n")]
        [InlineData("")]
        [InlineData(null)]
        public void IdPerigoso_NaoLeNemApaga(string? id)
        {
            var service = Service();
            Import(service, PackSamples.Pack());

            Assert.False(IconPackService.IsValidId(id));
            Assert.Null(service.Search(id!, null, 0, 10));
            Assert.Null(service.Image(id!, 0));
            Assert.Null(service.License(id!));
            Assert.False(service.Delete(id!));
            Assert.Single(service.List());
        }

        [Fact]
        public void IndiceAlteradoNoDisco_NaoSaiDaPasta()
        {
            var id = Import(Service(), PackSamples.Pack()).Id;
            var index = Path.Combine(_directory, id, "pack.json");
            File.WriteAllText(index, File.ReadAllText(index).Replace("0.png", "../../../segredo.png"));

            Assert.Empty(Service().List());
            Assert.Null(Service().Image(id, 0));
        }

        [Fact]
        public void Exclui()
        {
            var service = Service();
            var id = Import(service, PackSamples.Pack()).Id;

            Assert.True(service.Delete(id));
            Assert.False(service.Delete(id));
            Assert.Empty(service.List());
            Assert.Null(service.Image(id, 0));
            Assert.Empty(Directory.GetFileSystemEntries(_directory));
        }
    }

    public class IconPackEndpointTests : IClassFixture<WebApplicationFactory<DroidDeck.Program>>
    {
        private readonly WebApplicationFactory<DroidDeck.Program> _factory;

        public IconPackEndpointTests(WebApplicationFactory<DroidDeck.Program> factory) => _factory = factory;

        private HttpClient Client(string language = "pt-BR")
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", ApiKeyProvider.GetKey());
            client.DefaultRequestHeaders.Add("Accept-Language", language);
            return client;
        }

        [Fact]
        public async Task SemChave_401()
        {
            var client = _factory.CreateClient();
            foreach (var path in new[]
                     {
                         "/api/iconpacks", "/api/iconpacks/a-0123abcd/icons", "/api/iconpacks/a-0123abcd/icons/0",
                         "/api/iconpacks/a-0123abcd/license",
                     })
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsync("/api/iconpacks", new ByteArrayContent(PackSamples.Pack()))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.DeleteAsync("/api/iconpacks/a-0123abcd")).StatusCode);
        }

        [Fact]
        public async Task ImportaListaBuscaServeEExclui()
        {
            var client = Client();
            var imported = await client.PostAsync("/api/iconpacks",
                new ByteArrayContent(PackSamples.Pack("Pacote do endpoint")));
            Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
            var info = (await imported.Content.ReadFromJsonAsync<JsonObject>())!;
            var id = (string)info["id"]!;
            Assert.Equal(2, (int)info["count"]!);
            Assert.Equal(0, (int)info["skipped"]!["tooLarge"]!);
            Assert.True((bool)info["hasLicense"]!);

            Assert.Contains((await client.GetFromJsonAsync<JsonArray>("/api/iconpacks"))!,
                p => (string?)p!["id"] == id && (string?)p["author"] == "Autora");

            var page = (await client.GetFromJsonAsync<JsonObject>($"/api/iconpacks/{id}/icons?q=b&limit=1"))!;
            Assert.Equal(1, (int)page["total"]!);
            Assert.Equal("svg", (string?)page["items"]![0]!["type"]);
            Assert.Equal(1, (int)page["items"]![0]!["index"]!);

            var svg = await client.GetAsync($"/api/iconpacks/{id}/icons/1");
            Assert.Equal("image/svg+xml", svg.Content.Headers.ContentType!.MediaType);
            Assert.Equal("nosniff", Assert.Single(svg.Headers.GetValues("X-Content-Type-Options")));
            var policy = Assert.Single(svg.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("default-src 'none'", policy);
            Assert.Contains("sandbox", policy);
            Assert.DoesNotContain("allow-", policy);
            Assert.Equal("attachment", svg.Content.Headers.ContentDisposition!.DispositionType);
            Assert.StartsWith("<svg", await svg.Content.ReadAsStringAsync());

            var license = await client.GetAsync($"/api/iconpacks/{id}/license");
            Assert.Equal("text/plain", license.Content.Headers.ContentType!.MediaType);
            Assert.Equal("Licenca de teste", await license.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/iconpacks/{id}/icons/99")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/iconpacks/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/iconpacks/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/iconpacks/{id}/icons")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/iconpacks/{id}/license")).StatusCode);
            // Os arquivos temporarios do envio nao ficam.
            Assert.Empty(Directory.GetFiles(Path.Combine(AppPaths.RoamingDir, "IconPacks")));
        }

        [Fact]
        public async Task Erro_VemNoIdiomaDoPedido()
        {
            var response = await Client("en").PostAsync("/api/iconpacks",
                new ByteArrayContent(PackSamples.Text("nada")));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"];
            Assert.Equal("Not a valid icon pack. Protected or encrypted packs aren't supported.", error);
        }
    }
}
