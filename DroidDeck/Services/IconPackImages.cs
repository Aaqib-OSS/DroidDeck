using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DroidDeck.Services
{
    /// <summary>
    /// Confere pelo conteudo as imagens de um pacote de icones. Raster: assinatura e tamanho
    /// em pixels lidos do cabecalho. SVG: XML sem script nem referencia externa, regravado
    /// sem DOCTYPE e sem instrucoes de processamento.
    /// </summary>
    public static class IconPackImages
    {
        /// <summary>Maior lado aceito: um PNG pequeno em bytes pode ser enorme decodificado.</summary>
        public const int MaxDimension = 2048;
        public const int MaxSvgElements = 5000;
        public const int MaxSvgDepth = 64;
        public const int MaxSvgUses = 500;

        /// <summary>Tipos aceitos (extensao do arquivo gravado) e o Content-Type de cada um.</summary>
        public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>
        {
            ["png"] = "image/png",
            ["jpg"] = "image/jpeg",
            ["gif"] = "image/gif",
            ["webp"] = "image/webp",
            ["svg"] = "image/svg+xml",
        };

        /// <summary>
        /// Tipo e tamanho de uma imagem raster pelo cabecalho. Null se nao e PNG, JPEG, GIF
        /// nem WEBP, ou se o cabecalho nao diz o tamanho.
        /// </summary>
        public static (string type, int width, int height)? ReadRaster(byte[] d)
        {
            static int Big16(byte[] b, int i) => b[i] << 8 | b[i + 1];
            static int Little16(byte[] b, int i) => b[i] | b[i + 1] << 8;
            static int Little24(byte[] b, int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16;
            static bool At(byte[] b, int i, string ascii)
            {
                if (i + ascii.Length > b.Length) return false;
                for (var k = 0; k < ascii.Length; k++)
                    if (b[i + k] != ascii[k]) return false;
                return true;
            }
            static (string, int, int)? Sized(string type, long w, long h) =>
                w > 0 && h > 0 ? (type, (int)Math.Min(w, int.MaxValue), (int)Math.Min(h, int.MaxValue)) : null;

            if (d.Length >= 24 && d.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            {
                if (!At(d, 12, "IHDR")) return null;
                return Sized("png", (long)Big16(d, 16) << 16 | (uint)Big16(d, 18), (long)Big16(d, 20) << 16 | (uint)Big16(d, 22));
            }
            if (d.Length >= 10 && (At(d, 0, "GIF87a") || At(d, 0, "GIF89a")))
                return Sized("gif", Little16(d, 6), Little16(d, 8));
            if (d.Length >= 30 && At(d, 0, "RIFF") && At(d, 8, "WEBP"))
            {
                if (At(d, 12, "VP8X")) return Sized("webp", Little24(d, 24) + 1, Little24(d, 27) + 1);
                if (At(d, 12, "VP8 ") && d[23] == 0x9D && d[24] == 0x01 && d[25] == 0x2A)
                    return Sized("webp", Little16(d, 26) & 0x3FFF, Little16(d, 28) & 0x3FFF);
                if (At(d, 12, "VP8L") && d[20] == 0x2F)
                {
                    var bits = BitConverter.ToUInt32(d, 21);
                    return Sized("webp", (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
                }
                return null;
            }
            if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
            {
                // Percorre os segmentos ate o SOF, que tem o tamanho.
                var i = 2;
                while (i + 9 < d.Length)
                {
                    if (d[i] != 0xFF) return null;
                    var marker = d[i + 1];
                    if (marker == 0xFF) { i++; continue; }
                    if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
                        return Sized("jpg", Big16(d, i + 7), Big16(d, i + 5));
                    if (marker is 0xD9 or 0xDA) return null;
                    if (marker is 0x01 or >= 0xD0 and <= 0xD7) { i += 2; continue; }
                    i += 2 + Big16(d, i + 2);
                }
            }
            return null;
        }

        private static readonly HashSet<string> ForbiddenElements = new(StringComparer.OrdinalIgnoreCase)
        {
            "script", "foreignObject", "iframe", "object", "embed", "audio", "video", "handler", "listener",
        };

        // NonBacktracking: tempo linear. O conteudo e hostil, e um "/*" sem fim repetido (ou
        // espacos sem fim depois de "url(") travaria um regex comum por minutos.
        private static readonly Regex CssUrl = new(@"url\s*\(\s*[""']?\s*(?<target>[^)""']*)",
            RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

        private static readonly Regex CssComment =
            new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.NonBacktracking);

        private static readonly Regex SafeDataUri =
            new(@"^data:image/(png|jpeg|jpg|gif|webp)[;,]", RegexOptions.IgnoreCase);

        /// <summary>
        /// Le um SVG e devolve a versao regravada, ou null se nao e um SVG ou se tem algo que
        /// nao aceitamos: script, evento, conteudo embutido, referencia para fora do proprio
        /// arquivo, ou referencias encadeadas (que se multiplicam ao desenhar).
        /// </summary>
        public static byte[]? SanitizeSvg(byte[] data)
        {
            var settings = new XmlReaderSettings
            {
                // O DOCTYPE (comum em SVG de editor) e pulado sem ser lido: entidades
                // declaradas nele viram erro, e nada externo e buscado.
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreProcessingInstructions = true,
                IgnoreComments = true,
            };
            XDocument doc;
            try
            {
                // Primeiro so conta: um arquivo com niveis demais nem vira arvore.
                using (var reader = XmlReader.Create(new MemoryStream(data), settings))
                {
                    var elements = 0;
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element) continue;
                        if (++elements > MaxSvgElements || reader.Depth > MaxSvgDepth) return null;
                    }
                }
                using var second = XmlReader.Create(new MemoryStream(data), settings);
                doc = XDocument.Load(second);
            }
            catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException)
            {
                return null;
            }

            var root = doc.Root;
            if (root == null || root.Name.LocalName != "svg" ||
                root.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg"))
                return null;

            var all = root.DescendantsAndSelf().ToList();
            foreach (var element in all)
            {
                var name = element.Name.LocalName;
                if (ForbiddenElements.Contains(name) || element.Name.NamespaceName == "http://www.w3.org/1999/xhtml")
                    return null;
                if (name.Equals("style", StringComparison.OrdinalIgnoreCase) && !IsSafeCss(element.Value))
                    return null;
                foreach (var attribute in element.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration) continue;
                    var key = attribute.Name.LocalName;
                    var value = attribute.Value.Trim();
                    if (key.StartsWith("on", StringComparison.OrdinalIgnoreCase)) return null;
                    if (key == "base" && attribute.Name.Namespace == XNamespace.Xml) return null;
                    if (key.Equals("href", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("src", StringComparison.OrdinalIgnoreCase))
                    {
                        if (value.Length > 0 && value[0] != '#' && !SafeDataUri.IsMatch(value)) return null;
                    }
                    // <set attributeName="href"> trocaria um link depois da conferencia.
                    if (key == "attributeName" &&
                        (value.EndsWith("href", StringComparison.OrdinalIgnoreCase) ||
                         value.StartsWith("on", StringComparison.OrdinalIgnoreCase)))
                        return null;
                    if (value.Contains("javascript:", StringComparison.OrdinalIgnoreCase)) return null;
                    if ((key == "style" || value.Contains('(')) && !IsSafeCss(value)) return null;
                }
            }

            if (HasChainedReferences(all)) return null;
            return System.Text.Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
        }

        /// <summary>So url(#algo) ou imagem embutida; sem @import nem escapes que escondam isso.</summary>
        private static bool IsSafeCss(string css)
        {
            if (css.Contains('\\') || css.Contains("@import", StringComparison.OrdinalIgnoreCase) ||
                css.Contains("image-set", StringComparison.OrdinalIgnoreCase) ||
                css.Contains("src(", StringComparison.OrdinalIgnoreCase))
                return false;
            // Comentarios no meio de "url(" nao escondem o alvo.
            css = CssComment.Replace(css, " ");
            return CssUrl.Matches(css).All(m =>
            {
                var target = m.Groups["target"].Value.Trim();
                return target.StartsWith('#') || SafeDataUri.IsMatch(target);
            });
        }

        /// <summary>
        /// &lt;use&gt; e mask sao desenhados de novo a cada referencia: um que aponta para outro
        /// multiplica o desenho a cada nivel (poucas linhas travariam o aparelho).
        /// </summary>
        private static bool HasChainedReferences(List<XElement> all)
        {
            static bool Expands(XElement e) =>
                e.Name.LocalName == "use" || e.Attributes().Any(a =>
                    a.Name.LocalName == "mask" ||
                    (a.Name.LocalName == "style" && a.Value.Contains("mask", StringComparison.OrdinalIgnoreCase)));

            var uses = all.Where(e => e.Name.LocalName == "use").ToList();
            if (uses.Count > MaxSvgUses) return true;

            var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var element in all)
                if (element.Attribute("id")?.Value is { Length: > 0 } id)
                    byId.TryAdd(id, element);

            // Cada alvo e conferido uma vez, por mais usos que tenha.
            var targets = uses
                .SelectMany(u => u.Attributes().Where(a => a.Name.LocalName == "href"))
                .Select(a => a.Value.Trim())
                .Where(v => v.StartsWith('#'))
                .Select(v => byId.GetValueOrDefault(v[1..]))
                .OfType<XElement>()
                .Distinct();
            var containers = all.Where(e => e.Name.LocalName is "mask" or "pattern");
            if (targets.Any(t => t.DescendantsAndSelf().Any(Expands))) return true;
            return containers.Any(c => c.Descendants().Any(Expands));
        }
    }
}
