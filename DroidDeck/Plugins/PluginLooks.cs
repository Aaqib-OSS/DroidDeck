using Microsoft.Extensions.Logging;

namespace DroidDeck.Plugins
{
    /// <summary>Status de uma tecla de plugin, como vai para os clientes.</summary>
    public static class PluginStatus
    {
        public const string Running = "running";
        public const string Starting = "starting";
        public const string Stopped = "stopped";
        public const string Failed = "failed";
        /// <summary>Plugin nao instalado, desativado, ou acao que ele nao tem ou nao roda aqui.</summary>
        public const string Unavailable = "unavailable";
        public const string Disabled = "disabled";
        public const string Unsupported = "unsupported";
    }

    /// <summary>
    /// Como uma tecla de plugin aparece agora. Nunca e gravado no perfil. Title e o titulo do
    /// plugin (ou o padrao do manifest): o rotulo que o usuario deu ao botao, quando existe,
    /// vale mais. Image e sempre um data URI conferido (PNG de ate 144 px, WEBP ou SVG limpo).
    /// </summary>
    public sealed record PluginLook(
        string Plugin, string Action, string? Title, string? Image, int State,
        bool ShowTitle, string TitleAlignment, string? TitleColor, int? FontSize, string Status,
        PluginDialLook? Dial = null);

    /// <summary>
    /// Um item da tela de um dial, pronto para desenhar numa area de 200 x 100: ja conferido,
    /// com cores "#rrggbb" (ou "transparent", ou um degrade "0:#..,1:#..") e imagens em data URI.
    /// </summary>
    public sealed record PluginDialItem(
        string Key, string Type, int X, int Y, int Width, int Height, int ZOrder, double Opacity)
    {
        public string? Background { get; init; }
        public string? Text { get; init; }
        public string? Color { get; init; }
        public string? Alignment { get; init; }
        public int? FontSize { get; init; }
        public int? FontWeight { get; init; }
        public string? Overflow { get; init; }
        public string? Image { get; init; }
        public double? Value { get; init; }
        public double? Min { get; init; }
        public double? Max { get; init; }
        public int? Subtype { get; init; }
        public int? BorderWidth { get; init; }
        public int? BarHeight { get; init; }
        public string? BarBackground { get; init; }
        public string? BarFill { get; init; }
        public string? BarBorder { get; init; }
    }

    /// <summary>A tela de um dial que esta rodando: fundo, itens (de baixo para cima) e o que os gestos fazem.</summary>
    public sealed record PluginDialLook(
        IReadOnlyList<PluginDialItem> Items, string? Background, PluginDialTriggers? Triggers)
    {
        public bool Equals(PluginDialLook? other) => other != null && Background == other.Background
            && Triggers == other.Triggers && Items.SequenceEqual(other.Items);

        public override int GetHashCode() => HashCode.Combine(Background, Triggers, Items.Count);
    }

    public sealed record PluginLookDelta(string ButtonId, string Slot, PluginLook? Look);

    public sealed record PluginFeedbackMessage(string ButtonId, string Slot, string Kind);

    public sealed record PluginDeckState(bool Enabled, Dictionary<string, Dictionary<string, PluginLook>> Buttons)
    {
        /// <summary>
        /// Este PC aceita segurar teclas de plugin (HoldPlugin no hub). Um PC mais antigo nao
        /// manda o campo, e o app aperta pelo /press como antes.
        /// </summary>
        public bool Hold => true;

        /// <summary>Este PC tem dials (RotatePlugin e TouchPlugin no hub).</summary>
        public bool Dials => true;
    }

    internal readonly record struct LookKey(string ButtonId, string Slot);

    /// <summary>De onde um visual e montado. Image e o valor cru do plugin (null = o do manifest).</summary>
    internal sealed record LookSource(
        string Plugin, string Action, PluginManifest? Manifest, string? Title, string? Image, int State, string Status)
    {
        public bool IsDial { get; init; }

        /// <summary>A tela do dial enquanto o plugin roda.</summary>
        public PluginDialState? Dial { get; init; }
    }

    /// <summary>
    /// Junta as mudancas de visual antes de mandar aos clientes: cada tecla vai no maximo uma
    /// vez por intervalo e cada leva tem um teto de bytes, entao um plugin que anima a tecla
    /// nao inunda o celular. As imagens so sao decodificadas na hora de enviar: as
    /// intermediarias, descartadas, nao custam nada.
    /// </summary>
    internal sealed class PluginLooks : IAsyncDisposable
    {
        public const string StateEvent = "ReceivePluginState";
        public const string LookEvent = "ReceivePluginLook";
        public const string FeedbackEvent = "ReceivePluginFeedback";

        private const int MaxDeltasPerFlush = 32;
        private const int MaxCharsPerFlush = 1536 * 1024;
        /// <summary>Soma das imagens da tela de um dial.</summary>
        private const int MaxDialLookChars = 800 * 1024;
        /// <summary>Lado maximo de uma imagem da tela de um dial (o dobro dos 200 x 100).</summary>
        private const int DialImageSize = 400;
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);

        // DialImages: o que ja foi convertido (valor cru -> data URI), para uma barra que muda
        // nao reconverter os icones a cada vez.
        private sealed record Rendered(PluginManifest? Manifest, string? Raw, int State, string? Image)
        {
            public PluginDialState? DialState { get; init; }
            public Dictionary<(string raw, bool manifest), string?> DialImages { get; init; } = new();
        }

        private readonly Func<string, object, Task> _send;
        private readonly ILogger _logger;
        private readonly TimeSpan _feedbackInterval;
        private readonly object _lock = new();
        private readonly SemaphoreSlim _flushing = new(1, 1);
        private readonly Dictionary<LookKey, LookSource> _sources = new();
        private readonly Dictionary<LookKey, PluginLook> _published = new();
        private readonly Dictionary<LookKey, Rendered> _images = new();
        private readonly Dictionary<LookKey, long> _feedbackAt = new();
        private readonly Queue<LookKey> _queue = new();
        private readonly HashSet<LookKey> _dirty = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public PluginLooks(Func<string, object, Task> send, TimeSpan interval, TimeSpan feedbackInterval, ILogger logger)
        {
            _send = send;
            _logger = logger;
            _feedbackInterval = feedbackInterval;
            _loop = Task.Run(() => LoopAsync(interval));
        }

        private async Task LoopAsync(TimeSpan interval)
        {
            using var timer = new PeriodicTimer(interval);
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                {
                    try { await FlushAsync().ConfigureAwait(false); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Plugin look update failed"); }
                }
            }
            catch (OperationCanceledException) { }
        }

        public void Set(LookKey key, LookSource source)
        {
            lock (_lock)
            {
                if (_sources.TryGetValue(key, out var old) && old == source) return;
                _sources[key] = source;
                Mark(key);
            }
        }

        public void Retain(IReadOnlySet<LookKey> keys)
        {
            lock (_lock)
            {
                foreach (var key in _sources.Keys.Where(k => !keys.Contains(k)).ToList())
                {
                    _sources.Remove(key);
                    _images.Remove(key);
                    Mark(key);
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _sources.Clear();
                _published.Clear();
                _images.Clear();
                _feedbackAt.Clear();
                _queue.Clear();
                _dirty.Clear();
            }
        }

        private void Mark(LookKey key)
        {
            if (_dirty.Add(key)) _queue.Enqueue(key);
        }

        public Dictionary<string, Dictionary<string, PluginLook>> Snapshot()
        {
            lock (_lock)
                return _published.GroupBy(p => p.Key.ButtonId)
                    .ToDictionary(g => g.Key, g => g.ToDictionary(p => p.Key.Slot, p => p.Value));
        }

        /// <summary>showOk / showAlert: passageiro, sem estado, no maximo um por tecla por intervalo.</summary>
        public void Feedback(LookKey key, PluginFeedback kind)
        {
            lock (_lock)
            {
                var now = Environment.TickCount64;
                if (_feedbackAt.TryGetValue(key, out var last) && now - last < _feedbackInterval.TotalMilliseconds) return;
                _feedbackAt[key] = now;
            }
            _ = SendAsync(FeedbackEvent,
                new PluginFeedbackMessage(key.ButtonId, key.Slot, kind == PluginFeedback.Ok ? "ok" : "alert"));
        }

        public Task SendStateAsync(PluginDeckState state) => SendAsync(StateEvent, state);

        public async Task FlushAsync()
        {
            await _flushing.WaitAsync().ConfigureAwait(false);
            try
            {
                int pending;
                lock (_lock) pending = _queue.Count;
                var sent = 0;
                var chars = 0;
                while (pending-- > 0 && sent < MaxDeltasPerFlush && chars < MaxCharsPerFlush)
                {
                    LookKey key;
                    LookSource? source;
                    Rendered? cached;
                    lock (_lock)
                    {
                        if (!_queue.TryDequeue(out key)) break;
                        _dirty.Remove(key);
                        _sources.TryGetValue(key, out source);
                        _images.TryGetValue(key, out cached);
                    }

                    PluginLook? look = null;
                    if (source != null)
                    {
                        if (cached == null || !ReferenceEquals(cached.Manifest, source.Manifest)
                            || cached.Raw != source.Image || cached.State != source.State
                            || !ReferenceEquals(cached.DialState, source.Dial))
                        {
                            var images = cached != null && ReferenceEquals(cached.Manifest, source.Manifest)
                                ? cached.DialImages : new Dictionary<(string raw, bool manifest), string?>();
                            var keyImage = cached != null && ReferenceEquals(cached.Manifest, source.Manifest)
                                && cached.Raw == source.Image && cached.State == source.State
                                ? cached.Image : Render(source);
                            cached = new Rendered(source.Manifest, source.Image, source.State, keyImage)
                            {
                                DialState = source.Dial,
                                DialImages = images,
                            };
                        }
                        look = Build(source, cached);
                    }

                    lock (_lock)
                    {
                        // Mudou enquanto era montado: ja esta na fila de novo.
                        _sources.TryGetValue(key, out var current);
                        if (!ReferenceEquals(current, source)) continue;
                        if (look == null)
                        {
                            if (!_published.Remove(key)) continue;
                        }
                        else
                        {
                            _images[key] = cached!;
                            if (_published.TryGetValue(key, out var before) && before == look) continue;
                            _published[key] = look;
                        }
                    }
                    sent++;
                    chars += (look?.Image?.Length ?? 0) + (look?.Dial?.Background?.Length ?? 0)
                        + (look?.Dial?.Items.Sum(i => i.Image?.Length ?? 0) ?? 0);
                    await SendAsync(LookEvent, new PluginLookDelta(key.ButtonId, key.Slot, look)).ConfigureAwait(false);
                }
            }
            finally
            {
                _flushing.Release();
            }
        }

        private string? Render(LookSource source)
        {
            try
            {
                if (source.Manifest is not { } manifest) return null;
                var action = manifest.Action(source.Action);
                // Num dial a imagem solta (para um app antigo) e o icone do dial.
                return PluginImages.FromPlugin(source.Image, manifest.Folder)
                    ?? (source.IsDial ? PluginImages.FromManifest(action?.Encoder.Icon, manifest.Folder) : null)
                    // Sem imagem do plugin (ou uma recusada): vale a do estado no manifest.
                    ?? PluginImages.FromManifest(action?.State(source.State).Image, manifest.Folder)
                    ?? PluginImages.FromManifest(action?.Icon, manifest.Folder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Plugin {Plugin} sent an image that could not be processed", source.Plugin);
                return null;
            }
        }

        private PluginLook Build(LookSource source, Rendered rendered)
        {
            var action = source.Manifest?.Action(source.Action);
            var state = action?.State(source.State) ?? new PluginManifestState();
            var title = source.Title ?? state.Title;
            if (title != null)
                title = new string(title.Where(c => c == '\n' || !char.IsControl(c)).Take(128).ToArray());

            PluginDialLook? dial = null;
            if (source.Dial is { } screen && source.Manifest is { } manifest && action != null)
            {
                try { dial = Compose(screen, source, manifest, action, state, rendered.DialImages); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Plugin {Plugin} sent a dial screen that could not be processed", source.Plugin);
                }
            }
            if (source.IsDial)
                title ??= dial?.Items.FirstOrDefault(i => i.Key == "title")?.Text ?? action?.Name;

            return new PluginLook(source.Plugin, source.Action, title, rendered.Image, source.State, state.ShowTitle,
                state.TitleAlignment ?? "bottom", state.TitleColor, state.FontSize, source.Status, dial);
        }

        private static PluginDialLook Compose(PluginDialState screen, LookSource source, PluginManifest manifest,
            PluginManifestAction action, PluginManifestState state, Dictionary<(string raw, bool manifest), string?> cache)
        {
            var used = new HashSet<(string raw, bool manifest)>();
            var chars = 0;

            string? Convert(string? raw, bool fromManifest)
            {
                if (string.IsNullOrEmpty(raw)) return null;
                var key = (raw, fromManifest);
                if (!cache.TryGetValue(key, out var data))
                    cache[key] = data = fromManifest
                        ? PluginImages.FromManifest(raw, manifest.Folder, DialImageSize)
                        : PluginImages.FromPlugin(raw, manifest.Folder, DialImageSize);
                used.Add(key);
                if (data == null || chars + data.Length > MaxDialLookChars) return null;
                chars += data.Length;
                return data;
            }

            var background = Convert(action.Encoder.Background, fromManifest: true);
            var items = new List<PluginDialItem>();
            foreach (var item in screen.Layout.Items)
            {
                var props = screen.Props(item);
                if (props.Enabled == false) continue;
                // "title" segue o que o usuario e o manifest dizem sobre o titulo.
                if (item.Key == "title" && !state.ShowTitle) continue;

                var wire = new PluginDialItem(item.Key, item.Type, item.X, item.Y, item.Width, item.Height,
                    props.ZOrder ?? 0, props.Opacity ?? 1)
                {
                    Background = props.Background,
                };
                switch (item.Type)
                {
                    case "text":
                        var isTitle = item.Key == "title";
                        wire = wire with
                        {
                            Text = isTitle
                                ? PluginLayout.CleanText(source.Title ?? state.Title ?? props.Value ?? action.Name,
                                    PluginLayout.MaxTextChars)
                                : props.Value ?? "",
                            Color = (isTitle ? state.TitleColor : null) ?? props.Color,
                            Alignment = props.Alignment,
                            FontSize = props.FontSize,
                            FontWeight = props.FontWeight,
                            Overflow = props.Overflow,
                        };
                        break;
                    case "pixmap":
                        var chosen = screen.Items.GetValueOrDefault(item.Key)?.Value;
                        var isIcon = item.Key == "icon";
                        var picture = Convert(string.IsNullOrEmpty(chosen) ? null : chosen, fromManifest: false)
                            ?? (isIcon ? Convert(source.Image, fromManifest: false) : null)
                            ?? Convert(item.Props.Value, fromManifest: false);
                        // O item "icon" sem nada mostra o icone do dial (ou o da acao).
                        if (isIcon)
                            picture ??= Convert(action.Encoder.Icon, fromManifest: true)
                                ?? Convert(state.Image, fromManifest: true)
                                ?? Convert(action.Icon, fromManifest: true);
                        wire = wire with { Image = picture };
                        break;
                    default:
                        var min = props.Min ?? 0;
                        var max = props.Max ?? 100;
                        wire = wire with
                        {
                            Value = Math.Clamp(props.Number ?? min, min, max),
                            Min = min,
                            Max = max,
                            Subtype = props.Subtype ?? 4,
                            BorderWidth = props.BorderWidth ?? 2,
                            BarHeight = item.Type == "gbar" ? props.BarHeight ?? 10 : null,
                            BarBackground = props.BarBackground,
                            BarFill = props.BarFill,
                            BarBorder = props.BarBorder,
                        };
                        break;
                }
                items.Add(wire);
            }

            // Imagens que nao estao mais na tela saem da memoria.
            foreach (var key in cache.Keys.Where(k => !used.Contains(k)).ToList()) cache.Remove(key);
            return new PluginDialLook(items.OrderBy(i => i.ZOrder).ToList(), background, screen.Triggers);
        }

        private async Task SendAsync(string name, object payload)
        {
            try { await _send(name, payload).WaitAsync(SendTimeout).ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "Could not send {Event}", name); }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await _loop.ConfigureAwait(false);
        }
    }
}
