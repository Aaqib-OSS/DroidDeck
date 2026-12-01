using System.Text.Json;
using System.Text.Json.Nodes;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// Quais arquivos de um plugin o servidor do Property Inspector entrega, e com que
    /// cabecalhos. A pagina e codigo de terceiros: o pedido e tratado como hostil.
    /// </summary>
    internal static class PluginInspectorFiles
    {
        public const string Prefix = "/pi/";
        /// <summary>Caminho reservado (dentro da sessao) do script que chama a funcao de conexao.</summary>
        public const string BootstrapPath = "~droiddeck/bootstrap.js";
        /// <summary>Caminho reservado do script que roda antes dos scripts da pagina.</summary>
        public const string ShimPath = "~droiddeck/shim.js";
        private const int MaxDepth = 16;
        private const long MaxLocaleBytes = 1024 * 1024;
        private const int MaxLocaleDepth = 8;

        // Os arquivos de idioma do formato de plugin: na raiz, ao lado do manifest.json.
        private static readonly HashSet<string> LocaleNames = new(
            new[] { "en", "de", "es", "fr", "ja", "ko", "zh_CN", "zh_TW" }.Select(l => l + ".json"),
            StringComparer.OrdinalIgnoreCase);

        // Lista fechada: so o que uma pagina carrega por tag ou CSS. Fica de fora tudo o que o
        // plugin costuma gravar enquanto roda (logs, .json com tokens ou cache, bancos). A unica
        // excecao de .json sao os textos traduzidos (ver Locale).
        private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".htm"] = "text/html; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".js"] = "text/javascript; charset=utf-8",
            [".mjs"] = "text/javascript; charset=utf-8",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".svg"] = "image/svg+xml",
            [".ico"] = "image/x-icon",
            [".woff"] = "font/woff",
            [".woff2"] = "font/woff2",
            [".ttf"] = "font/ttf",
            [".otf"] = "font/otf",
        };

        public static string? ContentType(string path) => ContentTypes.GetValueOrDefault(Path.GetExtension(path));

        public static bool IsHtml(string path) =>
            Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm";

        /// <summary>
        /// Separa "/pi/{segredo}/a/b.css" a partir do alvo CRU do pedido (antes de o Kestrel
        /// decodificar e resolver ".."). Null para qualquer coisa fora do formato: barra ou
        /// contrabarra codificada, "..", nomes que o Windows reinterpretaria.
        /// </summary>
        public static (string secret, string[] segments)? ParseTarget(string? rawTarget)
        {
            if (rawTarget == null || rawTarget.Length > 1024) return null;
            var query = rawTarget.IndexOf('?');
            var path = query < 0 ? rawTarget : rawTarget[..query];
            if (!path.StartsWith(Prefix, StringComparison.Ordinal) || path.Contains('\\') || path.Contains('#'))
                return null;
            var parts = path[Prefix.Length..].Split('/');
            if (parts.Length < 2 || parts.Length > MaxDepth + 1) return null;

            var segments = new string[parts.Length - 1];
            for (var i = 1; i < parts.Length; i++)
            {
                var raw = parts[i];
                if (raw.Contains("%2f", StringComparison.OrdinalIgnoreCase)
                    || raw.Contains("%5c", StringComparison.OrdinalIgnoreCase)
                    || raw.Contains("%00", StringComparison.Ordinal))
                    return null;
                var decoded = Uri.UnescapeDataString(raw);
                if (!IsSafeSegment(decoded)) return null;
                segments[i - 1] = decoded;
            }
            return (parts[0], segments);
        }

        // Um '%' que sobra depois de decodificar uma vez e codificacao dupla: recusado.
        private static bool IsSafeSegment(string part) =>
            PluginPackage.IsSafeSegment(part) && part.IndexOfAny(new[] { '/', '\\', '%' }) < 0;

        /// <summary>
        /// O arquivo dentro da pasta do plugin, ou null. Cada pedaco e comparado com os nomes
        /// que a pasta realmente tem, entao nome curto 8.3 ("ARQUIV~1.CSS") e nome de
        /// dispositivo nao abrem nada; link ou juncao no meio do caminho recusa o pedido.
        /// </summary>
        public static string? Resolve(string folder, IReadOnlyList<string> segments)
        {
            if (segments.Count == 0 || segments.Count > MaxDepth || !segments.All(IsSafeSegment)) return null;
            // Pasta dos logs que o SDK oficial escreve em execucao.
            if (segments.Any(s => s.Equals("logs", StringComparison.OrdinalIgnoreCase))) return null;
            if (ContentType(segments[^1]) == null) return null;
            // O nome real tambem precisa estar na lista de extensoes.
            return Walk(folder, segments) is { } file && ContentType(file.Name) != null ? file.FullName : null;
        }

        public static bool IsLocaleName(string name) => LocaleNames.Contains(name);

        /// <summary>
        /// Os textos traduzidos de um arquivo de idioma da raiz. O que sai NAO e o arquivo: e so
        /// o objeto "Localization" dele, e dentro dele so textos e objetos. Um arquivo com um
        /// desses nomes que o plugin tenha gravado com outra coisa nao entrega nada.
        /// </summary>
        public static byte[]? Locale(string folder, string name)
        {
            if (!IsLocaleName(name) || Walk(folder, new[] { name }) is not { } file || !IsLocaleName(file.Name))
                return null;
            try
            {
                if (file.Length > MaxLocaleBytes) return null;
                using var document = JsonDocument.Parse(File.ReadAllText(file.FullName), new JsonDocumentOptions
                    { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("Localization", out var strings)
                    || strings.ValueKind != JsonValueKind.Object) return null;
                return JsonSerializer.SerializeToUtf8Bytes(
                    new JsonObject { ["Localization"] = Texts(strings, 0) });
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException
                                          or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private static JsonObject Texts(JsonElement source, int depth)
        {
            var result = new JsonObject();
            foreach (var property in source.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    result[property.Name] = property.Value.GetString();
                else if (property.Value.ValueKind == JsonValueKind.Object && depth < MaxLocaleDepth)
                    result[property.Name] = Texts(property.Value, depth + 1);
            }
            return result;
        }

        private static FileInfo? Walk(string folder, IReadOnlyList<string> segments)
        {
            try
            {
                var directory = new DirectoryInfo(Path.GetFullPath(folder));
                FileSystemInfo? found = null;
                for (var i = 0; i < segments.Count; i++)
                {
                    found = directory.EnumerateFileSystemInfos()
                        .FirstOrDefault(e => e.Name.Equals(segments[i], StringComparison.OrdinalIgnoreCase));
                    if (found == null || found.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
                    if (i == segments.Count - 1) break;
                    if (found is not DirectoryInfo next) return null;
                    directory = next;
                }
                return found as FileInfo;
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException
                                          or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
        }

        /// <summary>
        /// A pagina de entrada declarada no manifest, em pedacos, se for um .html servivel.
        /// </summary>
        public static string[]? Entry(string folder, string? declared)
        {
            if (string.IsNullOrWhiteSpace(declared) || declared.Length > 300) return null;
            var path = declared.Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
            var segments = path.Split('/');
            return IsHtml(segments[^1]) && Resolve(folder, segments) != null ? segments : null;
        }

        /// <summary>
        /// A politica de cada resposta. "sandbox" sem allow-same-origin vale mesmo se alguem
        /// abrir o endereco direto: a origem fica opaca. Sem script remoto, sem formulario,
        /// sem iframe. A pagina so se conecta ao WebSocket deste servidor e le (fetch ou XHR) a
        /// propria pasta da sessao, onde valem as regras de arquivos acima.
        /// </summary>
        public static string ContentSecurityPolicy(int port, string secret, int configuratorPort)
        {
            // Com origem opaca, 'self' e ambiguo entre navegadores: o endereco vai explicito, e
            // preso a pasta desta sessao.
            var own = $"http://127.0.0.1:{port}{Prefix}{secret}/";
            return string.Join("; ",
                "default-src 'none'",
                $"script-src {own} 'unsafe-inline'",
                $"style-src {own} 'unsafe-inline'",
                $"img-src {own} data: blob:",
                $"font-src {own} data:",
                $"media-src {own} data:",
                $"connect-src ws://127.0.0.1:{port} {own}",
                "form-action 'none'",
                "object-src 'none'",
                "base-uri 'none'",
                "frame-src 'none'",
                "worker-src 'none'",
                // A CSP nao aceita IPv6 literal: quem abre o configurador por [::1] nao ve a tela.
                $"frame-ancestors http://localhost:{configuratorPort} http://127.0.0.1:{configuratorPort}",
                "sandbox allow-scripts allow-forms");
        }

        /// <summary>Para respostas sem sessao (404, pedidos recusados).</summary>
        public const string DeniedPolicy =
            "default-src 'none'; frame-ancestors 'none'; form-action 'none'; sandbox";
    }
}
