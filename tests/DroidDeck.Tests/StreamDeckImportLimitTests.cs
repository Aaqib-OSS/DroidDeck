using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DroidDeck.Services;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>
    /// Um .streamDeckProfile vem de terceiros (um plugin pode trazer um): poucos KB nao
    /// podem virar dezenas de milhares de botoes ou imagens na memoria.
    /// </summary>
    public class StreamDeckImportLimitTests
    {
        private static MemoryStream Zip(IEnumerable<(string name, byte[] data)> files)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, data) in files)
                {
                    using var s = zip.CreateEntry(name).Open();
                    s.Write(data);
                }
            ms.Position = 0;
            return ms;
        }

        private static byte[] Manifest(IEnumerable<string> coordinates, string? image = null)
        {
            var actions = new JsonObject();
            foreach (var coordinate in coordinates)
                actions[coordinate] = new JsonObject
                {
                    ["UUID"] = "com.elgato.streamdeck.profile.backtoparent",
                    ["States"] = new JsonArray(new JsonObject { ["Image"] = image }),
                };
            return Encoding.UTF8.GetBytes(new JsonObject { ["Name"] = "p", ["Actions"] = actions }.ToJsonString());
        }

        [Fact]
        public void UmaCasaSoTemUmBotao_MesmoEscritaDeVariosJeitos()
        {
            var coordinates = Enumerable.Range(1, 500).Select(i => new string('0', i) + ",0")
                .Concat(new[] { "-1,0", "0,-5" });

            var result = StreamDeckImport.Read(Zip(new[] { ("a.sdProfile/manifest.json", Manifest(coordinates)) }), 3, 5);

            var button = Assert.Single(result.Profiles.Single().Buttons);
            Assert.Equal((0, 0), (button.Row, button.Column));
        }

        [Fact]
        public void PaginaComCasasDemais_FicaSoComAsPrimeiras()
        {
            var coordinates = Enumerable.Range(0, 3000).Select(i => $"{i},0");

            var result = StreamDeckImport.Read(Zip(new[] { ("a.sdProfile/manifest.json", Manifest(coordinates)) }), 20, 20);

            Assert.InRange(result.Profiles.Single().Buttons.Count, 1, 100);
        }

        [Fact]
        public void PaginasDemais_Recusa()
        {
            var pages = Enumerable.Range(0, 201)
                .Select(i => ($"a.sdProfile/Profiles/p{i}.sdProfile/manifest.json", Manifest(new[] { "0,0" })));

            Assert.Throws<InvalidDataException>(() => StreamDeckImport.Read(Zip(pages), 3, 5));
        }

        [Fact]
        public void ImagemGrandeDemais_EmPixelsOuEmBytes_FicaDeFora()
        {
            // Um GIF vai como esta para o botao: o cabecalho diz 30000 x 30000.
            var huge = Gif(1024);
            huge[6] = huge[8] = 0x30;
            huge[7] = huge[9] = 0x75;
            var heavy = Gif(5 * 1024 * 1024);
            foreach (var image in new[] { huge, heavy })
            {
                var result = StreamDeckImport.Read(Zip(new[]
                {
                    ("a.sdProfile/manifest.json", Manifest(new[] { "0,0" }, "x.gif")),
                    ("a.sdProfile/x.gif", image),
                }), 3, 5);

                Assert.Null(result.Profiles.Single().Buttons.Single().IconBase64);
            }
        }

        [Fact]
        public void ImagensRepetidas_ParamNoTetoDoArquivo()
        {
            // O mesmo GIF, quase nada comprimido, repetido em muitos botoes.
            var gif = Gif(1536 * 1024);
            var files = Enumerable.Range(0, 20).SelectMany(i => new[]
            {
                ($"a.sdProfile/Profiles/p{i}.sdProfile/manifest.json", Manifest(new[] { "0,0", "1,0", "2,0" }, "x.gif")),
                ($"a.sdProfile/Profiles/p{i}.sdProfile/x.gif", gif),
            });

            var result = StreamDeckImport.Read(Zip(files), 3, 5);

            var chars = result.Profiles.SelectMany(p => p.Buttons).Sum(b => (long)(b.IconBase64?.Length ?? 0));
            Assert.InRange(chars, 1, 48L * 1024 * 1024);
            Assert.Equal(60, result.Buttons);
        }

        /// <summary>Um GIF valido de 8 x 8 completado com zeros ate o tamanho pedido.</summary>
        private static byte[] Gif(int length)
        {
            using var bitmap = new Bitmap(8, 8);
            using var ms = new MemoryStream();
            bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Gif);
            var data = new byte[System.Math.Max(length, (int)ms.Length)];
            ms.ToArray().CopyTo(data, 0);
            return data;
        }
    }
}
