using System.Text.RegularExpressions;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// Bibliotecas que o DroidDeck traz para as telas dos plugins. Muitas carregam a
    /// sdpi-components do site dela, e a politica da tela nao deixa nada vir de fora: a pagina
    /// de entrada passa a apontar para a copia daqui. A politica continua a mesma.
    /// Licencas em Plugins/Vendor/THIRD-PARTY-NOTICES.txt, que vai junto no programa.
    /// </summary>
    internal static class PluginInspectorLibraries
    {
        /// <summary>Caminho reservado (dentro da sessao) da copia da sdpi-components.</summary>
        public const string SdpiPath = "~droiddeck/sdpi-components.js";

        // So o src de um <script>, entre aspas, com o endereco exato das series v3 e v4. Outras
        // series, outros arquivos e outros sites continuam bloqueados pela politica.
        private static readonly Regex SdpiTag = new(
            @"(?<head><script\b[^<>]{0,500}?\ssrc\s*=\s*)(?<q>[""'])"
            + @"(?:https?:)?//sdpi-components\.dev/releases/v[34]/sdpi-components\.js\k<q>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        private static readonly Lazy<byte[]> SdpiBytes = new(() =>
        {
            using var resource = typeof(PluginInspectorLibraries).Assembly
                .GetManifestResourceStream("DroidDeck.vendor.sdpi-components.js")
                ?? throw new InvalidOperationException("sdpi-components is not embedded");
            using var copy = new MemoryStream();
            resource.CopyTo(copy);
            return copy.ToArray();
        });

        public static byte[] Sdpi => SdpiBytes.Value;

        /// <summary>Troca o endereco de fora pelo <paramref name="local"/>.</summary>
        public static string UseLocalCopies(string html, string local)
        {
            try
            {
                return SdpiTag.Replace(html, m => m.Groups["head"].Value
                    + m.Groups["q"].Value + local + m.Groups["q"].Value);
            }
            catch (RegexMatchTimeoutException) { return html; }
        }
    }
}
