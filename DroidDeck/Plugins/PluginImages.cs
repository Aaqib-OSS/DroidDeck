using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DroidDeck.Services;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// Imagem vinda de um plugin -> data URI que pode ir para os clientes. O conteudo e
    /// conferido pelos bytes (o tipo declarado nao vale nada), o tamanho e limitado, os
    /// rasters sao regravados como PNG de no maximo <see cref="KeySize"/> px e os SVG passam
    /// pela mesma limpeza dos pacotes de icones.
    /// </summary>
    public static class PluginImages
    {
        /// <summary>Lado maximo de uma imagem de tecla enviada aos clientes.</summary>
        public const int KeySize = 144;
        private const int MaxSourceDimension = 1024;
        private const int MaxRasterBytes = 1024 * 1024;
        private const int MaxSvgInput = 256 * 1024;
        private const int MaxSvgOutput = 128 * 1024;
        private const int MaxWebpBytes = 96 * 1024;

        private static readonly Regex DataReference =
            new(@"data:[^""')\s]*", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

        /// <summary>
        /// O valor de um setImage como o host o guarda: data URI, texto SVG ou o caminho
        /// absoluto de um arquivo ja conferido dentro de <paramref name="folder"/>. Null se
        /// nao for uma imagem aceitavel.
        /// </summary>
        /// <param name="maxSide">Lado maximo do que sai: o de uma tecla, ou mais na tela de um dial.</param>
        public static string? FromPlugin(string? value, string folder, int maxSide = KeySize)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return FromDataUri(value, maxSide);
            if (value.TrimStart().StartsWith('<')) return value.Length > MaxSvgInput ? null : Svg(Encoding.UTF8.GetBytes(value));

            // Conferido de novo aqui: nunca se le um arquivo de fora da pasta do plugin.
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!value.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
            var inside = PluginManifest.ResolveInside(root, value[(root.Length + 1)..]);
            return inside == null ? null : FromFile(inside, maxSide);
        }

        /// <summary>
        /// Imagem de um caminho do manifest, que vem sem extensao: vale o primeiro arquivo que
        /// existir (SVG, a versao @2x, a comum). Caminho com extensao tambem serve.
        /// </summary>
        public static string? FromManifest(string? relative, string folder, int maxSide = KeySize)
        {
            if (string.IsNullOrWhiteSpace(relative)) return null;
            foreach (var candidate in new[] { ".svg", "@2x.png", ".png", "@2x.gif", ".gif", ".jpg", "" })
                if (PluginManifest.ResolveInside(folder, relative + candidate) is { } file)
                    return FromFile(file, maxSide);
            return null;
        }

        private static string? FromFile(string path, int maxSide)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length > MaxRasterBytes) return null;
                return FromBytes(File.ReadAllBytes(path), maxSide);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static string? FromDataUri(string value, int maxSide)
        {
            var comma = value.IndexOf(',');
            if (comma < 0 || comma > 200 || value.Length > MaxRasterBytes * 2) return null;
            var header = value[..comma];
            if (!header.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
            var body = value[(comma + 1)..];
            byte[] bytes;
            try
            {
                bytes = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(body)
                    // O SDK aceita o SVG escrito direto no data URI, com ou sem escape.
                    : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
            }
            catch (FormatException)
            {
                return null;
            }
            return FromBytes(bytes, maxSide);
        }

        private static string? FromBytes(byte[] data, int maxSide)
        {
            if (data.Length > MaxRasterBytes) return null;
            if (IconPackImages.ReadRaster(data) is var (type, width, height))
            {
                if (width > MaxSourceDimension || height > MaxSourceDimension) return null;
                // O GDI+ nao le WEBP: so passa se ja estiver no tamanho.
                if (type == "webp")
                    return width <= maxSide && height <= maxSide && data.Length <= MaxWebpBytes
                        ? DataUri("image/webp", data) : null;
                return Reencode(data, maxSide);
            }
            return data.Length <= MaxSvgInput ? Svg(data) : null;
        }

        private static string? Reencode(byte[] data, int maxSide)
        {
            try
            {
                using var input = new MemoryStream(data);
                using var source = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
                var scale = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
                var width = Math.Max(1, (int)Math.Round(source.Width * scale));
                var height = Math.Max(1, (int)Math.Round(source.Height * scale));
                using var target = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(target))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(source, new Rectangle(0, 0, width, height));
                }
                using var output = new MemoryStream();
                target.Save(output, ImageFormat.Png);
                return DataUri("image/png", output.ToArray());
            }
            // O GDI+ responde arquivo corrompido com excecoes variadas.
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException
                                       or OutOfMemoryException or InvalidOperationException)
            {
                return null;
            }
        }

        private static string? Svg(byte[] data)
        {
            if (IconPackImages.SanitizeSvg(data) is not { } clean || clean.Length > MaxSvgOutput) return null;
            return EmbeddedImagesAreSmall(clean) ? DataUri("image/svg+xml", clean) : null;
        }

        /// <summary>
        /// Mais estrito que nos icones: uma imagem embutida no SVG tambem tem os pixels
        /// conferidos, senao um arquivo pequeno viraria uma imagem enorme na memoria do celular.
        /// </summary>
        private static bool EmbeddedImagesAreSmall(byte[] svg)
        {
            try
            {
                var doc = XDocument.Parse(Encoding.UTF8.GetString(svg));
                var texts = doc.Descendants().SelectMany(e => e.Attributes().Select(a => a.Value))
                    .Concat(doc.Descendants().Where(e => e.Name.LocalName == "style").Select(e => e.Value));
                foreach (var text in texts)
                {
                    if (!text.Contains("data:", StringComparison.OrdinalIgnoreCase)) continue;
                    // Base64 quebrado em linhas dentro do atributo.
                    var value = text.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                        ? string.Concat(text.Where(c => !char.IsWhiteSpace(c))) : text;
                    foreach (Match match in DataReference.Matches(value))
                    {
                        var comma = match.Value.IndexOf(',');
                        if (comma < 0 || !match.Value[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                            return false;
                        var bytes = Convert.FromBase64String(match.Value[(comma + 1)..]);
                        if (IconPackImages.ReadRaster(bytes) is not var (_, w, h)
                            || w > MaxSourceDimension || h > MaxSourceDimension)
                            return false;
                    }
                }
                return true;
            }
            catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException)
            {
                return false;
            }
        }

        private static string DataUri(string type, byte[] data) => "data:" + type + ";base64," + Convert.ToBase64String(data);
    }
}
