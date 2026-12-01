using System.Text.Json.Nodes;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// "Resources" de uma instancia (getResources / setResources): um mapa de chave para
    /// caminho de arquivo. No Stream Deck os arquivos vao junto quando a acao e exportada; o
    /// DroidDeck so guarda os TEXTOS, com as configuracoes da instancia. Ele nunca abre,
    /// confere, copia nem entrega o que um valor aponta: para o DroidDeck sao textos opacos,
    /// e por isso a tela de configuracao nao ganha com eles nenhum jeito de ler arquivos.
    /// </summary>
    internal static class PluginResources
    {
        public const int MaxEntries = 32;
        public const int MaxKeyChars = 128;
        public const int MaxValueChars = 1024;
        public const int MaxBytes = 16 * 1024;

        /// <summary>Uma copia, se for um objeto so de textos dentro dos limites; senao null.</summary>
        public static JsonObject? Read(JsonNode? payload)
        {
            if (payload is not JsonObject map || map.Count > MaxEntries) return null;
            foreach (var (key, node) in map)
            {
                if (key.Length is 0 or > MaxKeyChars) return null;
                if (node is not JsonValue value || !value.TryGetValue(out string? text) || text.Length > MaxValueChars)
                    return null;
            }
            return PluginHost.Fits(map, MaxBytes) ? (JsonObject)map.DeepClone() : null;
        }
    }
}
