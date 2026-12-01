using System.Globalization;
using System.Text.Json.Nodes;
using DroidDeck.Lib;

namespace DroidDeck.Plugins
{
    /// <summary>As ultimas linhas sobre um plugin: do DroidDeck, do processo e do logMessage dele.</summary>
    internal sealed class PluginLogBuffer
    {
        private const int MaxLines = 500;
        private const int MaxLineChars = 2100;
        private readonly Queue<string> _lines = new();

        public void Add(string text)
        {
            var line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + text.TrimEnd();
            if (line.Length > MaxLineChars) line = line[..MaxLineChars] + "...";
            lock (_lines)
            {
                _lines.Enqueue(line);
                while (_lines.Count > MaxLines) _lines.Dequeue();
            }
        }

        /// <summary>Poe antes as linhas de outro buffer, que ja tem a hora delas.</summary>
        public void Prepend(IReadOnlyList<string> older)
        {
            lock (_lines)
            {
                var newer = _lines.ToArray();
                _lines.Clear();
                foreach (var line in older.Concat(newer)) _lines.Enqueue(line);
                while (_lines.Count > MaxLines) _lines.Dequeue();
            }
        }

        public IReadOnlyList<string> Lines
        {
            get { lock (_lines) return _lines.ToArray(); }
        }
    }

    /// <summary>Uma tecla que deveria estar visivel para o plugin: um botao salvo e um gesto.</summary>
    internal sealed record DesiredInstance(
        string Context, string ButtonId, string Slot, string ActionUuid, int Column, int Row, string UserTitle)
    {
        /// <summary>Num dial: o controller "Encoder" e a linha sempre 0.</summary>
        public bool Dial { get; init; }

        /// <summary>Passo de multi-acao: sem casa no deck e sem visual proprio.</summary>
        public bool InMultiAction { get; init; }

        /// <summary>O gesto do botao onde a multi-acao esta (so para passo de multi-acao).</summary>
        public string? ParentSlot { get; init; }

        /// <summary>A tecla do deck que mostra o visual e o ok/alerta desta instancia.</summary>
        public LookKey Key => new(ButtonId, ParentSlot ?? Slot);
    }

    /// <summary>
    /// Cuida do processo de um plugin: so o sobe quando ha um botao salvo que o usa, mantem as
    /// instancias iguais ao que esta nos perfis (willAppear / willDisappear), entrega os
    /// toques e, se o plugin cair, tenta de novo com espera crescente e um limite. Tudo numa
    /// fila propria: um plugin lento ou com defeito so atrasa a si mesmo.
    /// </summary>
    internal sealed class PluginRunner : IAsyncDisposable, IPluginInspectorTarget
    {
        private const int MaxPendingPresses = 16;
        private const int MaxPendingInspectorMessages = 64;

        private enum InspectorKind { Settings, Resources, Global, ToPlugin }

        /// <summary>O que a tela de configuracao mandou e o plugin ainda vai receber.</summary>
        private sealed record InspectorItem(InspectorKind Kind, string Context, JsonNode? Payload, long At);

        private enum KeyKind { Tap, Down, Up, Rotate, Touch }

        /// <summary>Quanto um giro acumulado na fila pode chegar a valer.</summary>
        private const int MaxQueuedTicks = 100;

        /// <summary>Um item da fila de teclas. Done completa quando ele sai da fila, entregue ou nao.</summary>
        private sealed record KeyItem(string Context, KeyKind Kind, long At, int? DesiredState = null,
            TaskCompletionSource? Done = null)
        {
            // Um giro que ainda e o ultimo da fila recebe os seguintes (dentro de _lock).
            public long At { get; set; } = At;
            public int Ticks { get; set; }
            public int X { get; init; }
            public int Y { get; init; }
            public bool LongTouch { get; init; }
        }

        /// <summary>Uma tecla que alguem esta segurando: quem, e ate quando vale sem um aviso novo.</summary>
        private sealed class Hold
        {
            public required string ButtonId;
            public required long Since;
            public readonly Dictionary<string, long> Owners = new();
        }

        private sealed class Live
        {
            public required DesiredInstance Instance;
            public required PluginHost Host;
            public string? Title;
            public string? Image;
            public int State;
            public PluginDialState? Dial;
        }

        private readonly PluginManifest _manifest;
        private readonly PluginDataStore _store;
        private readonly PluginRuntimeServices _services;
        private readonly string _pluginId;
        private readonly object _lock = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly CancellationTokenSource _dispose = new();
        private readonly Queue<KeyItem> _presses = new();
        // O ultimo item posto na fila (dentro de _lock) e quando o ultimo giro saiu (so o laco).
        private KeyItem? _last;
        private long _rotatedAt;
        // Teclas seguradas (dentro de _lock) e as que o processo atual recebeu um keyDown sem
        // o keyUp (so o laco do plugin mexe). Sem dono na primeira, o keyUp tem que sair.
        private readonly Dictionary<string, Hold> _holds = new();
        private readonly HashSet<string> _down = new();
        private readonly PluginLogBuffer _log;
        private readonly Dictionary<string, Live> _live = new();
        // Telas de configuracao abertas (contexto -> sessao) e as que o processo atual ja
        // sabe que apareceram. Tudo que vem delas sai pela fila deste plugin, na ordem: o SDK
        // so responde (sendToPropertyInspector) depois do propertyInspectorDidAppear de uma
        // instancia que ja teve willAppear.
        private readonly Dictionary<string, string> _inspected = new();
        private readonly Dictionary<string, string> _appeared = new();
        private readonly Queue<InspectorItem> _inspectorQueue = new();
        // ApplicationsToMonitor: os declarados que o processo atual sabe que estao abertos (so o
        // laco do plugin mexe).
        private readonly HashSet<string> _openApps = new();
        // Avisos a entregar na proxima volta (dentro de _lock).
        private bool _woke;
        private bool _deviceChanged;
        private Dictionary<string, DesiredInstance> _desired = new();
        private CancellationTokenSource? _starting;
        private PluginHost? _host;
        private bool _allowed;
        private bool _restart;
        private int _failures;
        private long _nextStart;
        private long _startedAt;
        private long? _idleSince;
        private string _status = PluginStatus.Stopped;
        private L.Text? _error;
        private readonly Task _loop;

        public PluginRunner(string pluginId, PluginManifest manifest, PluginDataStore store,
            PluginRuntimeServices services, PluginLogBuffer log, bool allowed)
        {
            _log = log;
            _pluginId = pluginId;
            _manifest = manifest;
            _store = store;
            _services = services;
            _allowed = allowed;
            _loop = Task.Run(LoopAsync);
        }

        public string Status
        {
            get { lock (_lock) return _allowed ? _status : PluginStatus.Disabled; }
        }

        public L.Text? Error
        {
            get { lock (_lock) return _error; }
        }

        /// <summary>As teclas que devem estar visiveis agora (substitui a lista anterior).</summary>
        public void SetDesired(Dictionary<string, DesiredInstance> desired)
        {
            lock (_lock)
            {
                _desired = desired;
                // Botao apagado ou trocado com o dedo em cima: o aperto acaba aqui.
                foreach (var context in _holds.Keys.Where(c => !desired.ContainsKey(c)).ToList())
                    _holds.Remove(context);
                PublishLocked();
            }
            Wake();
        }

        public void SetAllowed(bool allowed)
        {
            lock (_lock)
            {
                if (_allowed == allowed) return;
                _allowed = allowed;
                // Reativar zera as falhas: e o jeito de o usuario tentar de novo.
                if (allowed) ResetFailuresLocked();
                else _starting?.Cancel();
                PublishLocked();
            }
            Wake();
        }

        /// <summary>O PC acordou. Um plugin parado nao tem o que saber.</summary>
        public void SystemWoke()
        {
            lock (_lock) _woke = _status == PluginStatus.Running;
            Wake();
        }

        public void DeviceChanged()
        {
            lock (_lock) _deviceChanged = true;
            Wake();
        }

        public void Restart()
        {
            lock (_lock) _restart = true;
            Wake();
        }

        /// <summary>
        /// Um toque (keyDown seguido de keyUp). A tarefa devolvida completa quando ele sai da
        /// fila, entregue ou descartado.
        /// </summary>
        public Task Press(string context, int? desiredState = null)
        {
            bool failed;
            DesiredInstance? target;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (!_desired.TryGetValue(context, out target)) return Task.CompletedTask;
                failed = !_allowed || _status == PluginStatus.Failed;
                if (!failed && _presses.Count < MaxPendingPresses)
                    EnqueueLocked(new KeyItem(context, KeyKind.Tap, Environment.TickCount64, desiredState, done));
                else done.TrySetResult();
            }
            if (failed) _services.Looks.Feedback(target.Key, PluginFeedback.Alert);
            else Wake();
            return done.Task;
        }

        /// <summary>
        /// Comeca a segurar a tecla: o plugin recebe o keyDown agora e o keyUp quando o
        /// ultimo dono soltar.
        /// </summary>
        public void HoldDown(string context, string owner)
        {
            bool failed;
            DesiredInstance? target;
            lock (_lock)
            {
                if (!_desired.TryGetValue(context, out target)) return;
                failed = !_allowed || _status == PluginStatus.Failed;
                var now = Environment.TickCount64;
                if (!failed && _holds.TryGetValue(context, out var held)) held.Owners[owner] = LeaseFrom(now);
                else if (!failed && _presses.Count < MaxPendingPresses)
                {
                    var hold = new Hold { ButtonId = target.ButtonId, Since = now };
                    hold.Owners[owner] = LeaseFrom(now);
                    _holds[context] = hold;
                    EnqueueLocked(new KeyItem(context, KeyKind.Down, now));
                }
            }
            if (failed) _services.Looks.Feedback(target.Key, PluginFeedback.Alert);
            else Wake();
        }

        /// <summary>
        /// Outro dono (ou o mesmo) apertando um botao que ja esta segurado: entra no aperto em
        /// vez de comecar outro, como numa tecla fisica. False se o botao nao esta segurado aqui.
        /// </summary>
        public bool JoinHold(string buttonId, string owner)
        {
            lock (_lock)
            {
                var hold = _holds.Values.FirstOrDefault(h => h.ButtonId == buttonId);
                if (hold == null) return false;
                hold.Owners[owner] = LeaseFrom(Environment.TickCount64);
                return true;
            }
        }

        /// <summary>O dono continua com o dedo na tecla: renova o prazo dele.</summary>
        public void KeepHold(string buttonId, string owner)
        {
            lock (_lock)
            {
                var until = LeaseFrom(Environment.TickCount64);
                foreach (var hold in _holds.Values)
                    if (hold.ButtonId == buttonId && hold.Owners.ContainsKey(owner)) hold.Owners[owner] = until;
            }
        }

        public void ReleaseHold(string buttonId, string owner) =>
            EndHolds((hold, id) => id == owner && hold.ButtonId == buttonId);

        /// <summary>Solta tudo o que o dono segura (conexao que caiu).</summary>
        public void ReleaseOwner(string owner) => EndHolds((_, id) => id == owner);

        /// <summary>
        /// Um giro do dial. Enquanto o plugin nao o recebe, os seguintes se somam a ele: quem
        /// gira rapido nao enche a fila. False se este plugin nao tem esse dial.
        /// </summary>
        public bool Rotate(string context, int ticks) => DialInput(context, now =>
        {
            // Pela referencia: o record compara por valor, e o item muda enquanto esta na fila.
            if (_last is { Kind: KeyKind.Rotate } last && last.Context == context
                && _presses.Any(queued => ReferenceEquals(queued, last)))
            {
                last.Ticks = Math.Clamp(last.Ticks + ticks, -MaxQueuedTicks, MaxQueuedTicks);
                last.At = now;
            }
            else if (_presses.Count < MaxPendingPresses)
                EnqueueLocked(new KeyItem(context, KeyKind.Rotate, now) { Ticks = ticks });
        });

        /// <summary>Um toque na tela do dial. False se este plugin nao tem esse dial.</summary>
        public bool Touch(string context, int x, int y, bool hold) => DialInput(context, now =>
        {
            if (_presses.Count < MaxPendingPresses)
                EnqueueLocked(new KeyItem(context, KeyKind.Touch, now) { X = x, Y = y, LongTouch = hold });
        });

        private bool DialInput(string context, Action<long> enqueue)
        {
            bool failed;
            DesiredInstance? target;
            lock (_lock)
            {
                if (!_desired.TryGetValue(context, out target) || !target.Dial) return false;
                failed = !_allowed || _status == PluginStatus.Failed;
                if (!failed) enqueue(Environment.TickCount64);
            }
            if (failed) _services.Looks.Feedback(target.Key, PluginFeedback.Alert);
            else Wake();
            return true;
        }

        private void EnqueueLocked(KeyItem item)
        {
            _presses.Enqueue(item);
            _last = item;
        }

        private long LeaseFrom(long now) => now + (long)_services.Options.HoldLease.TotalMilliseconds;

        // Tira os donos que casam; a tecla que fica sem dono entra na fila para subir.
        private int EndHolds(Func<Hold, string, bool> ends)
        {
            var released = 0;
            lock (_lock)
            {
                foreach (var (context, hold) in _holds.ToList())
                {
                    foreach (var owner in hold.Owners.Keys.Where(o => ends(hold, o)).ToList())
                        hold.Owners.Remove(owner);
                    if (hold.Owners.Count > 0) continue;
                    _holds.Remove(context);
                    // Sem o limite da fila: um keyUp nao pode se perder. So ha um por keyDown aceito.
                    EnqueueLocked(new KeyItem(context, KeyKind.Up, Environment.TickCount64));
                    released++;
                }
            }
            if (released > 0) Wake();
            return released;
        }

        // Os prazos de seguranca: sem aviso do dono (app travado, rede que sumiu sem fechar a
        // conexao) ou tempo demais apertada, a tecla sobe.
        private void ExpireHolds()
        {
            var now = Environment.TickCount64;
            var max = _services.Options.HoldMax.TotalMilliseconds;
            if (EndHolds((hold, owner) => now - hold.Since >= max || now >= hold.Owners[owner]) > 0)
                Write("released a held key: no news from whoever held it, or held for too long");
        }

        private void Wake()
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task LoopAsync()
        {
            while (!_dispose.IsCancellationRequested)
            {
                try
                {
                    bool idle;
                    lock (_lock) idle = _host == null && (!_allowed || _desired.Count == 0) && !_restart;
                    await _wake.WaitAsync(idle ? Timeout.InfiniteTimeSpan : _services.Options.Tick, _dispose.Token)
                        .ConfigureAwait(false);
                    await StepAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_dispose.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Nada que um plugin faca pode derrubar a fila dele, muito menos o servidor.
                    Write("host error: " + ex.Message);
                    await FailAsync(new L.Text("O plugin falhou: {error}", ("error", ex.Message))).ConfigureAwait(false);
                }
            }
            await StopHostAsync(graceful: true).ConfigureAwait(false);
        }

        private async Task StepAsync()
        {
            bool allowed, restart;
            int desired;
            lock (_lock)
            {
                allowed = _allowed;
                desired = _desired.Count;
                restart = _restart;
                _restart = false;
            }

            if (restart)
            {
                await StopHostAsync(graceful: true).ConfigureAwait(false);
                lock (_lock) ResetFailuresLocked();
            }

            ExpireHolds();

            if (!allowed)
            {
                ClearPresses();
                await StopHostAsync(graceful: true).ConfigureAwait(false);
                SetStatus(PluginStatus.Stopped);
                return;
            }

            if (_host is { Ended.IsCompleted: true } dead)
            {
                await CrashedAsync(dead).ConfigureAwait(false);
                return;
            }

            if (_host == null)
            {
                bool failed;
                lock (_lock) failed = _status == PluginStatus.Failed;
                if (desired == 0 || failed || Environment.TickCount64 < _nextStart)
                {
                    DropStalePresses(all: failed);
                    return;
                }
                await StartAsync().ConfigureAwait(false);
                if (_host == null) return;
            }

            await SystemEventsAsync(_host).ConfigureAwait(false);
            await ReconcileAsync(_host).ConfigureAwait(false);
            await ApplicationsAsync(_host).ConfigureAwait(false);
            await InspectorAsync(_host).ConfigureAwait(false);
            await PressAsync(_host).ConfigureAwait(false);

            // Sem nenhuma tecla ha um tempo: o processo nao fica de pe a toa. A folga evita
            // reiniciar o plugin quando um botao e apagado e recriado em seguida.
            if (desired > 0) _idleSince = null;
            else if (_idleSince == null) _idleSince = Environment.TickCount64;
            else if (Environment.TickCount64 - _idleSince >= _services.Options.IdleStop.TotalMilliseconds)
            {
                Write("no buttons use this plugin: stopping it");
                await StopHostAsync(graceful: true).ConfigureAwait(false);
                SetStatus(PluginStatus.Stopped);
                return;
            }

            if (_failures > 0 && Environment.TickCount64 - _startedAt >= _services.Options.StableAfter.TotalMilliseconds)
                _failures = 0;
        }

        private async Task SystemEventsAsync(PluginHost host)
        {
            bool woke, device;
            lock (_lock)
            {
                (woke, _woke) = (_woke, false);
                (device, _deviceChanged) = (_deviceChanged, false);
            }
            if (device) await host.DeviceChangedAsync(_services.HostOptions(null).Device).ConfigureAwait(false);
            if (woke) await host.SystemDidWakeUpAsync().ConfigureAwait(false);
        }

        // A consulta so acontece com o processo de pe e para um plugin que declarou aplicativos.
        // Os que ja estavam abertos quando ele subiu contam como abertos agora.
        private async Task ApplicationsAsync(PluginHost host)
        {
            if (_manifest.ApplicationsToMonitor.Count == 0) return;
            var running = _services.Processes.Running();
            foreach (var application in _manifest.ApplicationsToMonitor)
            {
                var open = running.Contains(ProcessSnapshot.Normalize(application));
                if (open == _openApps.Contains(application)) continue;
                if (open) _openApps.Add(application);
                else _openApps.Remove(application);
                await host.ApplicationAsync(application, open).ConfigureAwait(false);
            }
        }

        private async Task StartAsync()
        {
            string? nodePath = null;
            if (_manifest.Runtime == PluginRuntime.Node)
            {
                var needed = RequiredNode(_manifest);
                var node = _services.Node.Locate();
                if (node == null || node.Major < needed)
                {
                    // Nao adianta insistir: o usuario instala o Node e usa "reiniciar".
                    var error = node == null
                        ? new L.Text("Node.js não encontrado no PC. Instale o Node.js {version} ou mais novo (nodejs.org) e reinicie o plugin.",
                            ("version", needed))
                        : new L.Text("Este plugin precisa do Node.js {version} ou mais novo; o PC tem o {installed}.",
                            ("version", needed), ("installed", node.Version));
                    Write(error.Plain);
                    SetStatus(PluginStatus.Failed, error);
                    DropStalePresses(all: true);
                    return;
                }
                nodePath = node.Path;
            }

            SetStatus(PluginStatus.Starting, Error);
            var host = new PluginHost(_manifest, _services.HostOptions(nodePath), _services.Launcher)
            {
                GlobalSettings = _store.Global,
            };
            Subscribe(host);

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_dispose.Token);
            lock (_lock)
            {
                _starting = cancel;
                if (!_allowed) cancel.Cancel();
            }
            try
            {
                Write("starting");
                await host.StartAsync(cancel.Token).ConfigureAwait(false);
                _host = host;
                // A tela de configuracao pode ter mudado as globais enquanto o plugin subia.
                var global = _store.Global;
                if (!JsonNode.DeepEquals(global, host.GlobalSettings))
                    await host.ReceiveGlobalSettingsAsync(global).ConfigureAwait(false);
                _startedAt = Environment.TickCount64;
                _idleSince = null;
                Write("registered");
                SetStatus(PluginStatus.Running);
            }
            catch (OperationCanceledException)
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await host.DisposeAsync().ConfigureAwait(false);
                Write("start failed: " + ex.Message.Split('\n')[0].Trim());
                WritePluginLogTail();
                Retry(new L.Text("O plugin não iniciou. Veja os logs dele."));
            }
            finally
            {
                lock (_lock) _starting = null;
            }
        }

        internal static int RequiredNode(PluginManifest manifest) =>
            // O SDK oficial atual precisa do 20; um manifest pode pedir mais.
            Math.Max(20, SystemNodeLocator.Major(manifest.NodeVersion) ?? 20);

        private async Task CrashedAsync(PluginHost host)
        {
            var code = host.ExitCode;
            Write("stopped unexpectedly" + (code == null ? "" : $" (exit code {code})"));
            await StopHostAsync(graceful: false).ConfigureAwait(false);
            WritePluginLogTail();
            Retry(new L.Text("O plugin parou sozinho. Veja os logs dele."));
        }

        private async Task FailAsync(L.Text error)
        {
            try
            {
                await StopHostAsync(graceful: false).ConfigureAwait(false);
                Retry(error);
            }
            catch (Exception ex) { Write("host error: " + ex.Message); }
        }

        private void Retry(L.Text error)
        {
            var delays = _services.Options.RestartDelays;
            _failures++;
            if (_failures > delays.Count)
            {
                Write($"gave up after {_failures} failures");
                SetStatus(PluginStatus.Failed, error);
                DropStalePresses(all: true);
                return;
            }
            _nextStart = Environment.TickCount64 + (long)delays[_failures - 1].TotalMilliseconds;
            SetStatus(PluginStatus.Stopped, error);
        }

        private void ResetFailuresLocked()
        {
            _failures = 0;
            _nextStart = 0;
            _error = null;
            if (_status == PluginStatus.Failed) _status = PluginStatus.Stopped;
        }

        private async Task StopHostAsync(bool graceful)
        {
            var host = _host;
            if (host == null) return;

            // Parar, reiniciar ou cair encerra as telas de configuracao abertas do plugin.
            List<string> inspected;
            lock (_lock)
            {
                inspected = _appeared.Keys.ToList();
                _appeared.Clear();
                _inspectorQueue.Clear();
            }
            _services.Inspectors.ClosePlugin(_pluginId);

            if (graceful && !host.Ended.IsCompleted)
            {
                try
                {
                    foreach (var context in inspected)
                        await host.InspectorVisibilityAsync(context, false).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex) { Write("could not close the settings screen: " + ex.Message); }

                // Uma tecla apertada sobe antes de o plugin se despedir.
                try
                {
                    foreach (var context in _down.ToList()) await ReleaseKeyAsync(host, context).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    Write("could not release a held key: " + ex.Message);
                }

                List<string> contexts;
                lock (_lock) contexts = _live.Keys.ToList();
                try
                {
                    foreach (var context in contexts) await host.WillDisappearAsync(context).ConfigureAwait(false);
                    if (contexts.Count > 0) await DrainAsync(host).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    Write("could not say goodbye: " + ex.Message);
                }
            }

            _host = null;
            _openApps.Clear();
            lock (_lock)
            {
                // O processo que recebeu o keyDown acabou, e o aperto com ele. O que ainda esta
                // na fila (nao entregue) continua valendo para o proximo.
                foreach (var context in _down) _holds.Remove(context);
                _down.Clear();
                _live.Clear();
                if (_status == PluginStatus.Running) _status = PluginStatus.Stopped;
                PublishLocked();
            }
            await host.DisposeAsync().ConfigureAwait(false);
            _store.Flush();
        }

        // Um tempo para o que o plugin manda ao se despedir (um setSettings no onWillDisappear):
        // ate ele ficar quieto, com um teto.
        private async Task DrainAsync(PluginHost host)
        {
            var start = Environment.TickCount64;
            while (!host.Ended.IsCompleted
                   && Environment.TickCount64 - start < _services.Options.DrainMax.TotalMilliseconds
                   && Environment.TickCount64 - Math.Max(start, host.LastReceived) < _services.Options.DrainQuiet.TotalMilliseconds)
                await Task.Delay(20).ConfigureAwait(false);
        }

        private async Task ReconcileAsync(PluginHost host)
        {
            List<DesiredInstance> remove, add, retitle;
            lock (_lock)
            {
                // Mudar de casa (ou de tecla para dial) e sair e entrar de novo, como no
                // aplicativo da Elgato.
                static bool Moved(DesiredInstance a, DesiredInstance b) =>
                    a.Column != b.Column || a.Row != b.Row || a.Dial != b.Dial;
                remove = _live.Values.Select(l => l.Instance).Where(old =>
                    !_desired.TryGetValue(old.Context, out var now) || Moved(old, now)).ToList();
                add = _desired.Values.Where(d => !_live.TryGetValue(d.Context, out var l)
                    || Moved(l.Instance, d)).ToList();
                retitle = _desired.Values.Where(d => _live.TryGetValue(d.Context, out var l)
                    && !Moved(l.Instance, d) && l.Instance.UserTitle != d.UserTitle).ToList();
            }

            foreach (var instance in remove)
            {
                bool shown;
                lock (_lock) shown = _appeared.Remove(instance.Context);
                if (shown) await host.InspectorVisibilityAsync(instance.Context, false).ConfigureAwait(false);
                // Mudar de casa com a tecla apertada: ela sobe antes de sair.
                if (_down.Contains(instance.Context))
                {
                    lock (_lock) _holds.Remove(instance.Context);
                    await ReleaseKeyAsync(host, instance.Context).ConfigureAwait(false);
                }
                lock (_lock) _live.Remove(instance.Context);
                await host.WillDisappearAsync(instance.Context).ConfigureAwait(false);
            }

            foreach (var instance in add)
            {
                var action = _manifest.Action(instance.ActionUuid);
                if (action == null) continue;
                var stored = _store.Get(instance.Context);
                var state = stored != null && stored.State >= 0 && stored.State < action.StateCount ? stored.State : 0;
                lock (_lock)
                {
                    _live[instance.Context] = new Live { Instance = instance, Host = host, State = state };
                    PublishLocked();
                }
                await host.WillAppearAsync(instance.ActionUuid, instance.Column, instance.Row,
                    stored?.Settings, state, instance.Context, instance.InMultiAction, stored?.Resources,
                    instance.Dial).ConfigureAwait(false);
                if (instance.Dial)
                    lock (_lock)
                    {
                        // A tela inicial do dial, que o plugin pode ja ter mudado.
                        if (_live.TryGetValue(instance.Context, out var shown))
                            shown.Dial = host.GetInstance(instance.Context)?.Dial;
                        PublishLocked();
                    }
                // Um passo de multi-acao nao tem tecla, logo nao tem titulo.
                if (!instance.InMultiAction)
                    await host.TitleParametersDidChangeAsync(instance.Context, instance.UserTitle).ConfigureAwait(false);
            }

            foreach (var instance in retitle)
            {
                lock (_lock)
                    if (_live.TryGetValue(instance.Context, out var live)) live.Instance = instance;
                await host.TitleParametersDidChangeAsync(instance.Context, instance.UserTitle).ConfigureAwait(false);
            }
        }

        private async Task PressAsync(PluginHost host)
        {
            // So o que ja estava na fila: quem nao para de girar nao prende o laco aqui.
            int pending;
            lock (_lock) pending = _presses.Count;
            while (pending-- > 0 && !host.Ended.IsCompleted)
            {
                // No maximo um dialRotate por intervalo; enquanto espera, os giros se somam.
                bool rotation;
                lock (_lock) rotation = _presses.TryPeek(out var head) && head.Kind == KeyKind.Rotate;
                var wait = _rotatedAt + (long)_services.Options.RotateInterval.TotalMilliseconds - Environment.TickCount64;
                if (rotation && wait > 0) await Task.Delay((int)wait).ConfigureAwait(false);

                KeyItem? item;
                bool visible;
                lock (_lock)
                {
                    if (!_presses.TryDequeue(out item)) break;
                    visible = _live.TryGetValue(item.Context, out var live)
                        && (item.Kind is not (KeyKind.Rotate or KeyKind.Touch) || live.Instance.Dial);
                }
                try { await DeliverAsync(host, item, visible).ConfigureAwait(false); }
                finally { item.Done?.TrySetResult(); }
            }
            bool more;
            lock (_lock) more = _presses.Count > 0;
            if (more) Wake();

            // Rede de seguranca: nenhuma tecla fica apertada sem ninguem segurando.
            foreach (var context in _down.ToList())
            {
                bool held;
                lock (_lock) held = _holds.ContainsKey(context) || _presses.Any(p => p.Context == context);
                if (!held && !host.Ended.IsCompleted) await ReleaseKeyAsync(host, context).ConfigureAwait(false);
            }
        }

        private async Task DeliverAsync(PluginHost host, KeyItem item, bool visible)
        {
            if (item.Kind == KeyKind.Up)
            {
                await ReleaseKeyAsync(host, item.Context).ConfigureAwait(false);
                return;
            }
            if (item.Kind is KeyKind.Rotate or KeyKind.Touch)
            {
                // Giro e toque velhos nao sao repetidos: o volume saltaria muito depois.
                if (!visible || Environment.TickCount64 - item.At > _services.Options.DialTimeout.TotalMilliseconds) return;
                if (item.Kind == KeyKind.Touch)
                    await host.TouchTapAsync(item.Context, item.X, item.Y, item.LongTouch).ConfigureAwait(false);
                else if (item.Ticks != 0)
                {
                    _rotatedAt = Environment.TickCount64;
                    // "pressed" e o que o plugin recebeu, nao o que o cliente diz.
                    await host.DialRotateAsync(item.Context, item.Ticks, _down.Contains(item.Context))
                        .ConfigureAwait(false);
                }
                return;
            }
            if (!visible || Expired(item.At))
            {
                if (visible) Write("dropped a key press: the plugin took too long to be ready");
                if (item.Kind == KeyKind.Down) lock (_lock) _holds.Remove(item.Context);
                return;
            }
            if (item.Kind == KeyKind.Tap)
            {
                // Alguem esta segurando esta tecla: apertar de novo nao existe.
                if (_down.Contains(item.Context)) return;
                await host.KeyDownAsync(item.Context, item.DesiredState).ConfigureAwait(false);
                await host.KeyUpAsync(item.Context, item.DesiredState).ConfigureAwait(false);
                return;
            }
            await ReleaseKeyAsync(host, item.Context).ConfigureAwait(false);
            _down.Add(item.Context);
            await host.KeyDownAsync(item.Context).ConfigureAwait(false);
        }

        // So se o processo atual recebeu o keyDown.
        private async Task ReleaseKeyAsync(PluginHost host, string context)
        {
            if (_down.Remove(context)) await host.KeyUpAsync(context).ConfigureAwait(false);
        }

        private void ClearPresses()
        {
            lock (_lock)
            {
                foreach (var item in _presses) item.Done?.TrySetResult();
                _presses.Clear();
                // O que o processo ja recebeu continua em _down: o StopHostAsync solta.
                _holds.Clear();
            }
        }

        // ---- Property Inspector ----

        private async Task InspectorAsync(PluginHost host)
        {
            var visibility = new List<(string context, bool visible)>();
            List<InspectorItem> items;
            List<string> gone;
            var appeared = new HashSet<string>();
            lock (_lock)
            {
                // Tudo decidido de uma vez: o que chegar depois fica para a proxima volta.
                foreach (var (context, session) in _inspected)
                {
                    if (!_live.ContainsKey(context)) continue;
                    if (_appeared.TryGetValue(context, out var current))
                    {
                        if (current == session) continue;
                        visibility.Add((context, false));
                    }
                    visibility.Add((context, true));
                    _appeared[context] = session;
                }
                items = _inspectorQueue.ToList();
                _inspectorQueue.Clear();
                // Quem esta fechando ainda recebe o que a tela mandou antes de fechar.
                appeared.UnionWith(_appeared.Keys);
                gone = _appeared.Keys.Where(context => !_inspected.ContainsKey(context)).ToList();
                foreach (var context in gone) _appeared.Remove(context);
            }

            foreach (var (context, visible) in visibility)
                await host.InspectorVisibilityAsync(context, visible).ConfigureAwait(false);

            foreach (var item in items)
            {
                switch (item.Kind)
                {
                    // Sempre o que esta guardado agora: um setSettings do plugin que chegou
                    // depois nao e desfeito.
                    case InspectorKind.Settings:
                        if (_store.Get(item.Context) is { } stored)
                            await host.ReceiveSettingsAsync(item.Context, stored.Settings).ConfigureAwait(false);
                        break;
                    case InspectorKind.Resources:
                        if (_store.Get(item.Context) is { } kept)
                            await host.ReceiveResourcesAsync(item.Context, kept.Resources).ConfigureAwait(false);
                        break;
                    case InspectorKind.Global:
                        await host.ReceiveGlobalSettingsAsync(_store.Global).ConfigureAwait(false);
                        break;
                    case InspectorKind.ToPlugin:
                        if (!appeared.Contains(item.Context))
                        {
                            // A tecla ainda nao apareceu (o plugin esta subindo): tenta depois.
                            lock (_lock)
                                if (_inspected.ContainsKey(item.Context) && !Expired(item.At))
                                    _inspectorQueue.Enqueue(item);
                        }
                        else await host.SendFromInspectorAsync(item.Context, item.Payload).ConfigureAwait(false);
                        break;
                }
            }

            foreach (var context in gone)
                await host.InspectorVisibilityAsync(context, false).ConfigureAwait(false);
        }

        private void Enqueue(InspectorKind kind, string context, JsonNode? payload = null)
        {
            lock (_lock)
            {
                // Mudancas seguidas de configuracoes viram uma: o valor e lido na entrega.
                if (kind != InspectorKind.ToPlugin
                    && _inspectorQueue.LastOrDefault() is { } last && last.Kind == kind && last.Context == context)
                    return;
                if (_inspectorQueue.Count >= MaxPendingInspectorMessages) return;
                _inspectorQueue.Enqueue(new InspectorItem(kind, context, payload, Environment.TickCount64));
            }
            Wake();
        }

        PluginInspectorInstance? IPluginInspectorTarget.ReadInstance(string context)
        {
            DesiredInstance? desired;
            lock (_lock) _desired.TryGetValue(context, out desired);
            return desired != null && _store.Get(context) is { } stored
                ? new PluginInspectorInstance(desired.Column, desired.Row, stored.State, stored.Settings,
                    desired.InMultiAction) { Resources = stored.Resources, Dial = desired.Dial }
                : null;
        }

        JsonObject IPluginInspectorTarget.ReadGlobalSettings() => _store.Global;

        // Chamados com o lock do servidor da tela: aqui so se anota.
        void IPluginInspectorTarget.InspectorOpened(string context, string sessionId)
        {
            lock (_lock) _inspected[context] = sessionId;
            Wake();
        }

        void IPluginInspectorTarget.InspectorClosed(string context, string sessionId)
        {
            lock (_lock)
                if (_inspected.TryGetValue(context, out var current) && current == sessionId)
                    _inspected.Remove(context);
            Wake();
        }

        void IPluginInspectorTarget.InspectorSetSettings(string context, JsonObject settings)
        {
            _store.SetSettings(context, settings);
            Enqueue(InspectorKind.Settings, context);
        }

        void IPluginInspectorTarget.InspectorSetResources(string context, JsonObject resources)
        {
            _store.SetResources(context, resources);
            Enqueue(InspectorKind.Resources, context);
        }

        void IPluginInspectorTarget.InspectorSetGlobalSettings(JsonObject settings)
        {
            _store.SetGlobal(settings);
            Enqueue(InspectorKind.Global, "");
        }

        void IPluginInspectorTarget.InspectorSendToPlugin(string context, JsonNode? payload) =>
            Enqueue(InspectorKind.ToPlugin, context, payload);

        void IPluginInspectorTarget.InspectorOpenUrl(string url) => OpenUrl(url);

        void IPluginInspectorTarget.InspectorLog(string text) => Write("settings screen: " + text);

        private void OpenUrl(string url)
        {
            // O endereco pode ter um token: so o motivo de uma recusa vai para o log.
            var refused = _services.Urls.TryOpen(_pluginId, url);
            Write(refused == null ? "openUrl: opened on the PC" : "openUrl " + refused);
        }

        private bool Expired(long at) => Environment.TickCount64 - at > _services.Options.PressTimeout.TotalMilliseconds;

        // Um toque antigo nao pode disparar muito depois, quando o plugin finalmente subir. So
        // roda sem processo: nao ha tecla apertada, entao um keyUp na fila nao tem para quem ir.
        private void DropStalePresses(bool all)
        {
            var dropped = new List<LookKey>();
            lock (_lock)
            {
                while (_presses.TryPeek(out var item) && (all || item.Kind == KeyKind.Up || Expired(item.At)))
                {
                    _presses.Dequeue();
                    item.Done?.TrySetResult();
                    if (item.Kind == KeyKind.Up) continue;
                    if (item.Kind == KeyKind.Down) _holds.Remove(item.Context);
                    if (_desired.TryGetValue(item.Context, out var target)) dropped.Add(target.Key);
                }
                if (all) _holds.Clear();
            }
            foreach (var key in dropped) _services.Looks.Feedback(key, PluginFeedback.Alert);
        }

        private void Subscribe(PluginHost host)
        {
            host.Logged += Write;
            host.SettingsChanged += (context, settings) =>
            {
                _store.SetSettings(context, settings);
                _services.Inspectors.SettingsChanged(_pluginId, context);
            };
            host.ResourcesChanged += (context, resources) =>
            {
                _store.SetResources(context, resources);
                _services.Inspectors.ResourcesChanged(_pluginId, context);
            };
            host.GlobalSettingsChanged += settings =>
            {
                _store.SetGlobal(settings);
                _services.Inspectors.GlobalSettingsChanged(_pluginId);
            };
            host.InspectorMessage += (context, action, payload) =>
                _services.Inspectors.FromPlugin(_pluginId, context, action, payload);
            host.InstanceChanged += snapshot =>
            {
                _store.SetState(snapshot.Context, snapshot.State);
                lock (_lock)
                {
                    if (!_live.TryGetValue(snapshot.Context, out var live) || live.Host != host) return;
                    live.Title = snapshot.Title;
                    live.Image = snapshot.Image;
                    live.State = snapshot.State;
                    live.Dial = snapshot.Dial;
                    if (_desired.TryGetValue(snapshot.Context, out var desired)) PublishLocked(desired);
                }
            };
            host.Feedback += (context, feedback) =>
            {
                DesiredInstance? target;
                lock (_lock) _desired.TryGetValue(context, out target);
                if (target != null) _services.Looks.Feedback(target.Key, feedback);
            };
            host.OpenUrlRequested += OpenUrl;
            host.ProfileSwitchRequested += (profile, page) =>
            {
                if (_services.SwitchProfile(_pluginId, profile, page) is { } refused)
                    Write("switchToProfile ignored: " + refused);
            };
        }

        private void SetStatus(string status, L.Text? error = null)
        {
            lock (_lock)
            {
                if (_status == status && ReferenceEquals(_error, error)) return;
                _status = status;
                _error = error;
                PublishLocked();
            }
        }

        // So dentro de _lock: assim um visual de uma tecla que ja saiu da lista nao volta.
        private void PublishLocked()
        {
            foreach (var instance in _desired.Values) PublishLocked(instance);
        }

        private void PublishLocked(DesiredInstance instance)
        {
            if (instance.InMultiAction) return;
            var status = _allowed ? _status : PluginStatus.Unavailable;
            LookSource source;
            if (_live.TryGetValue(instance.Context, out var live) && status == PluginStatus.Running)
            {
                source = new LookSource(_pluginId, instance.ActionUuid, _manifest, live.Title, live.Image, live.State, status)
                {
                    IsDial = instance.Dial,
                    Dial = live.Dial,
                };
            }
            else
            {
                var state = _store.Get(instance.Context)?.State ?? 0;
                source = new LookSource(_pluginId, instance.ActionUuid, _manifest, null, null, state, status)
                {
                    IsDial = instance.Dial,
                };
            }
            _services.Looks.Set(instance.Key, source);
        }

        private void Write(string text) => _log.Add(text);

        // O SDK captura os erros de inicializacao e sai com codigo 0, sem nada no stderr: o
        // motivo so esta no log que ele escreve na pasta do plugin.
        private void WritePluginLogTail()
        {
            foreach (var line in PluginLogFiles.Tail(_manifest.Folder, 30)) Write(line);
        }

        public async ValueTask DisposeAsync()
        {
            lock (_lock) _starting?.Cancel();
            _dispose.Cancel();
            await _loop.ConfigureAwait(false);
            ClearPresses();
        }
    }

    /// <summary>O fim dos arquivos logs/*.log que o proprio plugin escreve na pasta dele.</summary>
    internal static class PluginLogFiles
    {
        private const int MaxBytes = 16 * 1024;

        public static IReadOnlyList<string> Tail(string pluginFolder, int maxLines)
        {
            try
            {
                var logs = new DirectoryInfo(Path.Combine(pluginFolder, "logs"));
                if (!logs.Exists || logs.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Array.Empty<string>();
                var newest = logs.GetFiles("*.log")
                    .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (newest == null) return Array.Empty<string>();

                // O plugin pode estar escrevendo agora.
                using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var start = Math.Max(0, stream.Length - MaxBytes);
                stream.Position = start;
                var buffer = new byte[(int)(stream.Length - start)];
                var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var lines = System.Text.Encoding.UTF8.GetString(buffer, 0, read)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return lines.Skip(start > 0 ? 1 : 0).TakeLast(maxLines)
                    .Select(l => $"[{newest.Name}] " + l.TrimEnd()).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }
    }
}
