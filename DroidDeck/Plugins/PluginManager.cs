using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DroidDeck.Hubs;
using DroidDeck.Lib;
using DroidDeck.Models;
using DroidDeck.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DroidDeck.Plugins
{
    /// <summary>Tempos e pastas do gerente de plugins. Os testes usam valores curtos.</summary>
    internal sealed record PluginManagerOptions
    {
        /// <summary>Null = %LocalAppData%\DroidDeck (ou DROIDDECK_DATA_DIR).</summary>
        public string? DataDir { get; init; }
        public TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(250);
        /// <summary>Espera antes de cada nova tentativa; acabando a lista, o plugin fica "failed".</summary>
        public IReadOnlyList<TimeSpan> RestartDelays { get; init; } =
            new[] { 1, 2, 4, 8, 16 }.Select(s => TimeSpan.FromSeconds(s)).ToArray();
        /// <summary>Tempo de pe para as falhas anteriores serem esquecidas.</summary>
        public TimeSpan StableAfter { get; init; } = TimeSpan.FromMinutes(1);
        public TimeSpan IdleStop { get; init; } = TimeSpan.FromSeconds(10);
        public TimeSpan DrainQuiet { get; init; } = TimeSpan.FromMilliseconds(300);
        public TimeSpan DrainMax { get; init; } = TimeSpan.FromSeconds(2);
        /// <summary>Um toque que o plugin nao pode receber em tanto tempo e descartado.</summary>
        public TimeSpan PressTimeout { get; init; } = TimeSpan.FromSeconds(10);
        /// <summary>No maximo um dialRotate por dial neste intervalo; os giros se somam.</summary>
        public TimeSpan RotateInterval { get; init; } = TimeSpan.FromMilliseconds(30);
        /// <summary>Um giro ou toque na tela que o plugin nao recebe em tanto tempo e descartado.</summary>
        public TimeSpan DialTimeout { get; init; } = TimeSpan.FromSeconds(2);
        /// <summary>
        /// Uma tecla segurada sobe se quem a segura ficar este tempo sem avisar de novo (o app
        /// avisa a cada 3 s): app travado, ou rede que sumiu sem fechar a conexao.
        /// </summary>
        public TimeSpan HoldLease { get; init; } = TimeSpan.FromSeconds(10);
        /// <summary>Teto de um aperto, mesmo com avisos (um toque que o navegador perdeu).</summary>
        public TimeSpan HoldMax { get; init; } = TimeSpan.FromMinutes(10);
        public TimeSpan LookInterval { get; init; } = TimeSpan.FromMilliseconds(200);
        public TimeSpan FeedbackInterval { get; init; } = TimeSpan.FromMilliseconds(500);
        public TimeSpan SaveDelay { get; init; } = TimeSpan.FromMilliseconds(500);
        public TimeSpan OrphanKeep { get; init; } = TimeSpan.FromDays(30);
        public TimeSpan ReconcileDelay { get; init; } = TimeSpan.FromMilliseconds(50);
        public TimeSpan RegistrationTimeout { get; init; } = TimeSpan.FromSeconds(15);
        public int MaxPlugins { get; init; } = 50;
        /// <summary>De quanto em quanto tempo os processos sao olhados (ApplicationsToMonitor).</summary>
        public TimeSpan AppPollInterval { get; init; } = TimeSpan.FromSeconds(2);
        /// <summary>Null = os processos do PC.</summary>
        public Func<IReadOnlySet<string>>? RunningProcesses { get; init; }
        /// <summary>Null = os avisos de energia do Windows.</summary>
        public IPowerEvents? Power { get; init; }
        /// <summary>Um plugin nao troca a tela do deck mais de uma vez neste intervalo.</summary>
        public TimeSpan ProfileSwitchInterval { get; init; } = TimeSpan.FromSeconds(1);
        public PluginPackageLimits Package { get; init; } = new();
        public PluginInspectorLimits Inspector { get; init; } = new();
    }

    /// <summary>Uma tela de configuracao aberta. Url ja tem o segredo da sessao.</summary>
    public sealed record PluginInspectorOpened(string Id, string Url);

    /// <summary>Por que a tela de configuracao nao abriu.</summary>
    public sealed class PluginInspectorException : LocalizedException
    {
        public int Status { get; }
        public PluginInspectorException(int status, string pt, params (string key, object? value)[] args)
            : base(pt, args) => Status = status;
    }

    /// <summary>O que as filas dos plugins usam.</summary>
    internal sealed record PluginRuntimeServices(
        PluginManagerOptions Options, IPluginLauncher Launcher, INodeLocator Node, UrlGate Urls,
        PluginLooks Looks, Func<string?, PluginHostOptions> HostOptions, PluginInspectorServer Inspectors,
        ProcessSnapshot Processes, Func<string, string?, int?, string?> SwitchProfile);

    public sealed record PluginActionInfo(
        string Id, string Name, string? Tooltip, string? Icon, IReadOnlyList<string> Controllers,
        bool Supported, bool HasPropertyInspector, bool Listed, int States,
        bool SupportedInMultiActions = true, IReadOnlyList<string>? StateNames = null, bool Dial = false);

    /// <param name="Requested">O plugin pediu para trocar para ele e ele nao estava instalado.</param>
    public sealed record PluginProfileInfo(string Name, bool Installed, bool Requested);

    public sealed record PluginInfo(
        string Id, string Name, string Version, string Author, string Description, string? Runtime,
        int? RequiredNode, bool Enabled, string Status, string? Error, int Buttons, string? Icon,
        IReadOnlyList<PluginActionInfo> Actions, IReadOnlyList<PluginProfileInfo>? Profiles = null);

    /// <summary>ReceivePluginProfile: os decks abrem este perfil; sem ele, voltam ao anterior.</summary>
    public sealed record PluginProfileSwitch(string Plugin, string? ProfileId);

    public sealed record PluginNodeInfo(bool Found, string? Version);

    public sealed record PluginOverview(bool Experimental, bool Enabled, PluginNodeInfo? Node, IReadOnlyList<PluginInfo> Plugins);

    /// <summary>
    /// Plugins do Stream Deck (experimental, desligado por padrao): instalar e desinstalar, um
    /// processo por plugin enquanto ha botoes dele, e a ligacao com o deck.
    ///
    /// Cada botao salvo + gesto com uma acao do tipo "plugin" e uma instancia do plugin, com um
    /// contexto estavel. Simplificacao: todas as instancias de todos os perfis ficam
    /// "visiveis" enquanto o plugin roda, mesmo as de um perfil que ninguem esta vendo.
    ///
    /// Com o recurso desligado nenhum processo nem socket de plugin e aberto.
    /// </summary>
    public sealed class PluginManager : IHostedService
    {
        public const string ProfileSwitchEvent = "ReceivePluginProfile";
        public const string ActionType = "plugin";
        public const string PluginParameter = "plugin";
        public const string ActionParameter = "action";
        /// <summary>Id de um passo de multi-acao: separa as configuracoes de dois passos iguais.</summary>
        public const string StepIdParameter = "instance";
        /// <summary>O estado escolhido num passo de multi-acao (userDesiredState).</summary>
        public const string StepStateParameter = "state";
        /// <summary>"Encoder" num botao que e um dial. Faz parte da acao (ActionPolicy).</summary>
        public const string ControllerParameter = "controller";
        public const string EncoderController = "Encoder";
        /// <summary>O maximo de ticks num so pedido de um cliente.</summary>
        public const int MaxTicksPerRequest = 24;
        private const int MaxPluginStepsPerAction = 100;
        private static readonly Regex StepId = new(@"\A[A-Za-z0-9_-]{1,40}\z");
        private const string Suffix = ".sdPlugin";

        private sealed class Installed
        {
            public required string Id;
            public required string Folder;
            public PluginManifest? Manifest;
            public L.Text? LoadError;
            public PluginRunner? Runner;
            public readonly PluginLogBuffer Log = new();
            // Dentro de _lock: os perfis pedidos sem estarem instalados e a ultima troca.
            public readonly HashSet<string> RequestedProfiles = new();
            public long? SwitchedAt;
            public Lazy<(string? plugin, Dictionary<string, string?> actions)>? Icons;
        }

        private sealed class Config
        {
            public bool Enabled { get; set; }
            public List<string> Disabled { get; set; } = new();
        }

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        private readonly StreamDeckConfigService _profiles;
        private readonly ILogger<PluginManager> _logger;
        private readonly PluginManagerOptions _options;
        private readonly PluginRuntimeServices _services;
        private readonly IPowerEvents _power;
        private readonly Func<string, object, Task> _send;
        private readonly PluginLooks _looks;
        private readonly PluginInspectorServer _inspectors;
        private readonly string _dataDir;
        private readonly string _pluginsDir;

        // _lock protege os dicionarios e nunca e segurado numa chamada ao servico de perfis (que
        // chama de volta, de dentro do lock dele, em ButtonCopied).
        private readonly object _lock = new();
        private readonly object _reconcileLock = new();
        private readonly SemaphoreSlim _manage = new(1, 1);
        private readonly SemaphoreSlim _changed = new(0, 1);
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, Installed> _installed = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PluginDataStore> _stores = new(StringComparer.OrdinalIgnoreCase);
        private Config _config = new();
        private bool _loaded;
        private volatile bool _active;
        private Task? _loop;

        public PluginManager(StreamDeckConfigService profiles, ILogger<PluginManager> logger, IHubContext<DeckHub> hub)
            : this(profiles, logger, (name, payload) => hub.Clients.All.SendAsync(name, payload),
                new PluginManagerOptions(), new SystemPluginLauncher(), new SystemNodeLocator(), new SystemUrlOpener())
        {
        }

        internal PluginManager(StreamDeckConfigService profiles, ILogger<PluginManager> logger,
            Func<string, object, Task> send, PluginManagerOptions options, IPluginLauncher launcher,
            INodeLocator node, IUrlOpener opener)
        {
            _profiles = profiles;
            _logger = logger;
            _options = options;
            _send = send;
            _dataDir = options.DataDir ?? AppPaths.LocalDir;
            _pluginsDir = Path.Combine(_dataDir, "Plugins");
            _looks = new PluginLooks(send, options.LookInterval, options.FeedbackInterval, logger);
            _inspectors = new PluginInspectorServer(options.Inspector, logger);
            _services = new PluginRuntimeServices(options, launcher, node, new UrlGate(opener), _looks, HostOptions,
                _inspectors, new ProcessSnapshot(
                    options.RunningProcesses ?? TriggerService.DefaultRunningProcesses, options.AppPollInterval),
                SwitchProfile);
            _power = options.Power ?? new SystemPowerEvents();
            _profiles.ProfilesChanged += OnProfilesChanged;
            _profiles.ButtonCopied += OnButtonCopied;
            _profiles.LayoutChanged += OnLayoutChanged;
        }

        // Chamado de dentro do lock dos perfis: so anota nas filas (_lock nunca e segurado numa
        // chamada ao servico de perfis, entao nao ha inversao).
        private void OnLayoutChanged()
        {
            foreach (var runner in Runners()) runner.DeviceChanged();
        }

        private void OnSystemResumed()
        {
            foreach (var runner in Runners()) runner.SystemWoke();
        }

        /// <summary>O recurso (experimental) esta ligado?</summary>
        public bool Enabled
        {
            get
            {
                lock (_lock)
                {
                    LoadLocked();
                    return _config.Enabled;
                }
            }
        }

        internal PluginLooks Looks => _looks;
        internal PluginInspectorServer Inspectors => _inspectors;

        public PluginDeckState GetState() =>
            new(Enabled, _active ? _looks.Snapshot() : new Dictionary<string, Dictionary<string, PluginLook>>());

        public static bool IsPluginAction(DeckAction? action) =>
            string.Equals(action?.Type, ActionType, StringComparison.OrdinalIgnoreCase);

        private static string Parameter(DeckAction action, string key) =>
            action.Parameters != null && action.Parameters.TryGetValue(key, out var v) ? v ?? "" : "";

        private static bool WantsDial(DeckAction action) =>
            Parameter(action, ControllerParameter).Equals(EncoderController, StringComparison.OrdinalIgnoreCase);

        /// <summary>O botao e um dial? So a acao do toque vale: apertar, girar e tocar sao dela.</summary>
        public static bool IsDial(DeckButton button) =>
            IsPluginAction(button.Action) && WantsDial(button.Action!);

        // A acao do plugin roda neste lugar do botao? Dial so no toque.
        private static bool Runs(PluginManifestAction declared, Found found) =>
            declared.Supports(WantsDial(found.Action)) && (!WantsDial(found.Action) || found.Slot == "tap");

        private PluginHostOptions HostOptions(string? nodePath)
        {
            var layout = _profiles.GetLayout();
            return new PluginHostOptions
            {
                NodePath = nodePath,
                Device = new PluginDevice("droiddeck-virtual", "DroidDeck", layout.Columns, layout.Rows, 0),
                Language = L.LanguageOf(CultureInfo.CurrentUICulture.Name),
                RegistrationTimeout = _options.RegistrationTimeout,
            };
        }

        // ---- Ciclo de vida ----

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            // Um problema aqui nao pode impedir o servidor de subir.
            try
            {
                await _manage.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    lock (_lock) LoadLocked();
                    if (_config.Enabled) Activate();
                }
                finally { _manage.Release(); }
                _loop = Task.Run(ReconcileLoopAsync);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not start the plugin manager");
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _stop.Cancel();
            if (_loop != null) await _loop.ConfigureAwait(false);
            await _manage.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await DeactivateAsync().ConfigureAwait(false);
                List<PluginDataStore> stores;
                lock (_lock) stores = _stores.Values.ToList();
                foreach (var store in stores) store.Flush();
            }
            finally { _manage.Release(); }
            await _looks.DisposeAsync().ConfigureAwait(false);
            _profiles.ProfilesChanged -= OnProfilesChanged;
            _profiles.ButtonCopied -= OnButtonCopied;
            _profiles.LayoutChanged -= OnLayoutChanged;
        }

        private async Task ReconcileLoopAsync()
        {
            try
            {
                while (true)
                {
                    await _changed.WaitAsync(_stop.Token).ConfigureAwait(false);
                    // Junta uma sequencia de gravacoes (restaurar um backup) numa passada so.
                    await Task.Delay(_options.ReconcileDelay, _stop.Token).ConfigureAwait(false);
                    try { Reconcile(); }
                    catch (Exception ex) { _logger.LogError(ex, "Could not update the plugin buttons"); }
                }
            }
            catch (OperationCanceledException) { }
        }

        // Chamado de dentro do lock dos perfis: so sinaliza.
        private void OnProfilesChanged()
        {
            if (!_active) return;
            try { _changed.Release(); }
            catch (SemaphoreFullException) { }
        }

        // Antes de a copia ser gravada. Vale tambem com o recurso desligado.
        private void OnButtonCopied(string sourceButtonId, string newButtonId)
        {
            try
            {
                List<string> ids;
                lock (_lock)
                {
                    LoadLocked();
                    ids = _installed.Keys.ToList();
                }
                foreach (var id in ids)
                    if (File.Exists(DataFile(id)) || HasStore(id))
                        Store(id).CopyButton(id, sourceButtonId, newButtonId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not copy plugin settings");
            }
        }

        private void Activate()
        {
            lock (_lock)
                foreach (var plugin in _installed.Values) CreateRunnerLocked(plugin);
            _active = true;
            // Um problema com o aviso do Windows nao impede os plugins de rodar.
            try { _power.Resumed += OnSystemResumed; }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not watch for the system waking up"); }
            Reconcile();
        }

        private async Task DeactivateAsync()
        {
            lock (_reconcileLock) _active = false;
            _power.Resumed -= OnSystemResumed;
            await _inspectors.StopAsync().ConfigureAwait(false);
            List<PluginRunner> runners;
            lock (_lock)
            {
                runners = _installed.Values.Select(p => p.Runner).OfType<PluginRunner>().ToList();
                foreach (var plugin in _installed.Values) plugin.Runner = null;
            }
            await Task.WhenAll(runners.Select(r => r.DisposeAsync().AsTask())).ConfigureAwait(false);
            _looks.Clear();
        }

        private void CreateRunnerLocked(Installed plugin)
        {
            if (plugin.Manifest == null || plugin.Runner != null) return;
            plugin.Runner = new PluginRunner(plugin.Id, plugin.Manifest, StoreLocked(plugin.Id), _services, plugin.Log,
                allowed: !IsDisabledLocked(plugin.Id));
        }

        private async Task RemoveRunnerAsync(Installed plugin)
        {
            PluginRunner? runner;
            lock (_reconcileLock)
            lock (_lock)
            {
                runner = plugin.Runner;
                plugin.Runner = null;
            }
            // Antes de mexer na pasta: desativar, atualizar e desinstalar passam por aqui.
            _inspectors.ClosePlugin(plugin.Id);
            if (runner != null) await runner.DisposeAsync().ConfigureAwait(false);
        }

        // ---- Ligacao com o deck ----

        /// <summary>
        /// Um uso de plugin num botao salvo. Slot e o gesto; num passo de multi-acao e o gesto
        /// mais a chave do passo, ParentSlot e o gesto e Parent a multi-acao salva.
        /// </summary>
        private sealed record Found(DeckButton Button, string Slot, DeckAction Action,
            string? ParentSlot = null, DeckAction? Parent = null, int StepIndex = -1);

        private static IEnumerable<Found> PluginSlots(IEnumerable<DeckProfile> profiles)
        {
            foreach (var profile in profiles)
            foreach (var button in profile.Buttons?.ToArray() ?? Array.Empty<DeckButton>())
            foreach (var slot in DeckButton.ActionSlots)
            {
                // A acao do estado ligado so vale num botao de dois estados.
                if (slot == "active" && !button.Toggle) continue;
                if (button.ActionFor(slot) is not { } action) continue;
                if (IsPluginAction(action)) yield return new Found(button, slot, action);
                else
                    foreach (var step in PluginSteps(button, slot, action))
                        yield return step;
            }
        }

        // Os passos de plugin de uma multi-acao salva. Multi-acao dentro de multi-acao nao roda.
        private static IEnumerable<Found> PluginSteps(DeckButton button, string slot, DeckAction multi)
        {
            if (!string.Equals(multi.Type, "multi", StringComparison.OrdinalIgnoreCase)) yield break;
            if (MultiStep.Parse(multi) is not { } steps) yield break;

            var used = new HashSet<string>();
            var count = 0;
            for (var index = 0; index < steps.Count && count < MaxPluginStepsPerAction; index++)
            {
                if (steps[index] is not { } step || !string.Equals(step.Type, ActionType, StringComparison.OrdinalIgnoreCase))
                    continue;
                var action = step.ToAction();
                count++;
                var id = Parameter(action, StepIdParameter);
                var key = StepId.IsMatch(id) ? "i-" + id : "";
                // Sem id (JSON escrito a mao) ou com id repetido: a ordem entre os iguais.
                if (key.Length == 0 || !used.Add(key))
                {
                    var same = $"n-{Parameter(action, PluginParameter)}/{Parameter(action, ActionParameter)}/";
                    var ordinal = 0;
                    while (!used.Add(same + ordinal)) ordinal++;
                    key = same + ordinal;
                }
                yield return new Found(button, slot + ":" + key, action, slot, multi, index);
            }
        }

        /// <summary>Deixa as instancias dos plugins iguais ao que esta salvo nos perfis.</summary>
        internal void Reconcile()
        {
            lock (_reconcileLock)
            {
                if (!_active) return;
                var slots = PluginSlots(_profiles.GetProfiles()).ToList();

                List<Installed> installed;
                lock (_lock) installed = _installed.Values.ToList();
                var byId = installed.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
                var desired = installed.ToDictionary(p => p.Id, _ => new Dictionary<string, DesiredInstance>(),
                    StringComparer.OrdinalIgnoreCase);
                var saved = installed.ToDictionary(p => p.Id, _ => new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
                var unavailable = new List<(LookKey key, LookSource look)>();
                var keys = new HashSet<LookKey>();

                foreach (var found in slots)
                {
                    var (button, slot, action) = (found.Button, found.Slot, found.Action);
                    var key = new LookKey(button.Id, slot);
                    if (!keys.Add(key)) continue;
                    var pluginId = Parameter(action, PluginParameter);
                    var actionId = Parameter(action, ActionParameter);
                    var context = PluginDataStore.Context(button.Id, slot, pluginId, actionId);
                    byId.TryGetValue(pluginId, out var plugin);
                    if (plugin != null) saved[plugin.Id].Add(context);

                    var declared = plugin?.Manifest?.Action(actionId);
                    var inMulti = found.ParentSlot != null;
                    var dial = slot == "tap" && WantsDial(action);
                    if (plugin?.Runner != null && declared != null && Runs(declared, found)
                        && (!inMulti || declared.SupportedInMultiActions))
                    {
                        Store(plugin.Id).Ensure(context, button.Id, slot, actionId);
                        // Um passo nao tem casa nem titulo: mover ou renomear o botao nao o afeta.
                        // Num dial a linha e sempre 0, como no Stream Deck +.
                        desired[plugin.Id][context] = new DesiredInstance(context, button.Id, slot, actionId,
                            inMulti ? 0 : button.Column, inMulti || dial ? 0 : button.Row,
                            inMulti ? "" : button.Label ?? "")
                        {
                            Dial = dial,
                            InMultiAction = inMulti,
                            ParentSlot = found.ParentSlot,
                        };
                    }
                    else if (!inMulti)
                    {
                        unavailable.Add((key, new LookSource(plugin?.Id ?? pluginId, actionId, plugin?.Manifest,
                            null, null, 0, PluginStatus.Unavailable) { IsDial = dial }));
                    }
                }

                var now = DateTime.UtcNow;
                foreach (var plugin in installed)
                {
                    plugin.Runner?.SetDesired(desired[plugin.Id]);
                    if (HasStore(plugin.Id)) Store(plugin.Id).Retain(saved[plugin.Id], now, _options.OrphanKeep);
                }
                foreach (var (key, look) in unavailable) _looks.Set(key, look);
                _looks.Retain(keys);
                // Botao apagado, ou com outro plugin ou outra acao: a tela dele fecha.
                _inspectors.CloseWhere(session => !desired.TryGetValue(session.Spec.PluginId, out var wanted)
                    || !wanted.ContainsKey(session.Spec.Context));
            }
        }

        /// <summary>
        /// Toque num botao salvo: manda keyDown e keyUp para a instancia dele. Quem entrega e a
        /// fila do plugin. Uma acao de plugin so roda a partir de um botao salvo: avulsa
        /// (/execute) ela nao tem instancia e e ignorada.
        /// </summary>
        public Task Press(string? buttonId, DeckAction action)
        {
            if (!Resolve(buttonId, found => found.ParentSlot == null, action, null, out _, out var runner,
                    out var context))
                return Task.CompletedTask;
            return runner.Press(context);
        }

        /// <summary>
        /// Um passo de plugin dentro de uma multi-acao. So roda se o passo estiver na multi-acao
        /// SALVA no botao, na mesma posicao. A tarefa completa quando o plugin recebeu o toque
        /// (ou ele foi descartado), para o passo seguinte nao passar na frente.
        /// </summary>
        public async Task PressStepAsync(string? buttonId, DeckAction action, DeckAction multi, int index)
        {
            if (!Resolve(buttonId,
                    found => found.StepIndex == index
                        && (ReferenceEquals(found.Parent, multi) || ActionPolicy.SameAction(found.Parent, multi)),
                    // A multi-acao que esta rodando, se ela ainda e o objeto salvo: dois gestos
                    // podem guardar multi-acoes iguais.
                    action, found => ReferenceEquals(found.Parent, multi), out var found, out var runner, out var context))
                return;
            int? desiredState = int.TryParse(Parameter(found.Action, StepStateParameter), NumberStyles.None,
                CultureInfo.InvariantCulture, out var state) ? state : null;
            // O teto cobre um plugin parado no meio da entrega.
            await Task.WhenAny(runner.Press(context, desiredState),
                Task.Delay(_options.PressTimeout + TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        }

        // ---- Dial: girar e tocar na tela. Apertar usa o mesmo caminho de segurar. ----

        /// <summary>
        /// O dial de um botao SALVO girou. Como no /press, o cliente manda so o id do botao.
        /// Ticks positivos sao no sentido horario.
        /// </summary>
        public void Rotate(string? buttonId, int ticks)
        {
            ticks = Math.Clamp(ticks, -MaxTicksPerRequest, MaxTicksPerRequest);
            if (ticks != 0) DialInput(buttonId, (runner, context) => runner.Rotate(context, ticks));
        }

        /// <summary>Um toque na tela do dial, na posicao (0 a 200, 0 a 100) dela.</summary>
        public void Touch(string? buttonId, int x, int y, bool hold)
        {
            x = Math.Clamp(x, 0, PluginLayout.CanvasWidth - 1);
            y = Math.Clamp(y, 0, PluginLayout.CanvasHeight - 1);
            DialInput(buttonId, (runner, context) => runner.Touch(context, x, y, hold));
        }

        private void DialInput(string? buttonId, Func<PluginRunner, string, bool> send)
        {
            if (!_active || string.IsNullOrEmpty(buttonId)) return;
            var button = _profiles.GetProfiles()
                .SelectMany(p => p.Buttons?.ToArray() ?? Array.Empty<DeckButton>())
                .FirstOrDefault(b => b.Id == buttonId);
            if (button == null || !IsDial(button)) return;
            var context = PluginDataStore.Context(button.Id, "tap",
                Parameter(button.Action!, PluginParameter), Parameter(button.Action!, ActionParameter));
            // Um giro chega muitas vezes por segundo: o caminho comum nao refaz a passada
            // pelos perfis.
            if (Runners().Any(r => send(r, context))) return;
            if (Resolve(buttonId, found => found.ParentSlot == null && found.Slot == "tap", button.Action!, null,
                    out _, out var runner, out var resolved))
                send(runner, resolved);
        }

        // ---- Segurar (ver PluginHoldService) ----

        /// <summary>keyDown agora; o keyUp sai quando o ultimo dono soltar (ou no prazo).</summary>
        public void HoldDown(string owner, string buttonId, DeckAction action)
        {
            if (Resolve(buttonId, found => found.ParentSlot == null, action, null, out _, out var runner, out var context))
                runner.HoldDown(context, owner);
        }

        public bool JoinHold(string owner, string buttonId) =>
            Runners().Count(r => r.JoinHold(buttonId, owner)) > 0;

        public void KeepHold(string owner, string buttonId)
        {
            foreach (var runner in Runners()) runner.KeepHold(buttonId, owner);
        }

        public void ReleaseHold(string owner, string buttonId)
        {
            foreach (var runner in Runners()) runner.ReleaseHold(buttonId, owner);
        }

        /// <summary>Uma conexao caiu: solta so o que ela segurava.</summary>
        public void ReleaseHoldOwner(string owner)
        {
            foreach (var runner in Runners()) runner.ReleaseOwner(owner);
        }

        private List<PluginRunner> Runners()
        {
            lock (_lock) return _installed.Values.Select(p => p.Runner).OfType<PluginRunner>().ToList();
        }

        // Do botao salvo ate a instancia que recebe a tecla. False (com o motivo no log) se a
        // acao nao e a que esta salva, ou se o plugin ou a acao nao estao disponiveis.
        private bool Resolve(string? buttonId, Func<Found, bool> where, DeckAction action,
            Func<Found, bool>? preferred, out Found found, out PluginRunner runner, out string context)
        {
            found = null!;
            runner = null!;
            context = "";
            if (!_active)
            {
                _logger.LogWarning("Plugin action ignored: plugins are turned off");
                return false;
            }
            var candidates = buttonId == null
                ? new List<Found>()
                : PluginSlots(_profiles.GetProfiles()).Where(f => f.Button.Id == buttonId && where(f)).ToList();
            // O mesmo objeto do perfil; se ele acabou de ser regravado, um igual.
            var match = candidates.FirstOrDefault(f => ReferenceEquals(f.Action, action))
                ?? candidates.Where(f => ActionPolicy.SameAction(f.Action, action))
                    .OrderByDescending(f => preferred?.Invoke(f) == true).FirstOrDefault();
            if (match == null)
            {
                _logger.LogWarning("Plugin action ignored: it only runs from a saved button, not from /execute");
                return false;
            }

            // O botao pode ter acabado de ser salvo.
            Reconcile();
            var pluginId = Parameter(match.Action, PluginParameter);
            var actionId = Parameter(match.Action, ActionParameter);
            PluginRunner? target = null;
            var refusedInMulti = false;
            lock (_lock)
                if (_installed.TryGetValue(pluginId, out var plugin)
                    && plugin.Manifest?.Action(actionId) is { } declared && Runs(declared, match))
                {
                    refusedInMulti = match.ParentSlot != null && !declared.SupportedInMultiActions;
                    if (!refusedInMulti) target = plugin.Runner;
                    pluginId = plugin.Id;
                }
            if (target == null)
            {
                _logger.LogWarning(refusedInMulti
                    ? "Plugin action ignored: the plugin does not allow it inside a multi-action"
                    : "Plugin action ignored: the plugin or the action is not available");
                _looks.Feedback(new LookKey(match.Button.Id, match.ParentSlot ?? match.Slot), PluginFeedback.Alert);
                return false;
            }
            found = match;
            runner = target;
            context = PluginDataStore.Context(match.Button.Id, match.Slot, pluginId, actionId);
            return true;
        }

        // ---- Gerenciamento (so pelo PC; ver PluginsController) ----

        public async Task SetEnabledAsync(bool enabled)
        {
            await _manage.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_lock)
                {
                    LoadLocked();
                    if (_config.Enabled == enabled) return;
                    _config.Enabled = enabled;
                    SaveLocked();
                }
                if (enabled) Activate();
                else await DeactivateAsync().ConfigureAwait(false);
                await _looks.SendStateAsync(GetState()).ConfigureAwait(false);
            }
            finally { _manage.Release(); }
        }

        /// <summary>Instala (ou atualiza, mantendo as configuracoes) um .streamDeckPlugin.</summary>
        public async Task<PluginInfo> InstallAsync(Stream package)
        {
            await _manage.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!Enabled) throw new LocalizedException("Ative os plugins (experimental) antes de instalar um plugin.");
                Directory.CreateDirectory(_pluginsDir);
                var staging = Path.Combine(_pluginsDir, ".staging-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var (folder, manifest) = await Task.Run(() => Unpack(package, staging)).ConfigureAwait(false);
                    var id = manifest.Uuid;

                    Installed? old;
                    lock (_lock)
                    {
                        _installed.TryGetValue(id, out old);
                        if (old == null && _installed.Count >= _options.MaxPlugins)
                            throw new LocalizedException("Limite de {max} plugins. Desinstale um antes de instalar outro.",
                                ("max", _options.MaxPlugins));
                    }
                    if (old != null) await RemoveRunnerAsync(old).ConfigureAwait(false);

                    var target = Path.Combine(_pluginsDir, id + Suffix);
                    var aside = Path.Combine(_pluginsDir, ".old-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        if (old != null && Directory.Exists(old.Folder)) Move(old.Folder, aside);
                        try { Move(folder, target); }
                        catch
                        {
                            if (old != null && Directory.Exists(aside)) Move(aside, old.Folder);
                            throw;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex, "Could not install plugin {Plugin}", id);
                        // A versao anterior continua.
                        if (old != null)
                            lock (_lock)
                                if (_active) CreateRunnerLocked(old);
                        Reconcile();
                        throw new LocalizedException("Não foi possível gravar o plugin. Feche o que estiver usando a pasta dele e tente de novo.");
                    }
                    TryDeleteDirectory(aside);

                    var plugin = Load(target, id);
                    lock (_lock)
                    {
                        if (old != null)
                        {
                            plugin.Log.Prepend(old.Log.Lines);
                            _installed.Remove(old.Id);
                        }
                        _installed[id] = plugin;
                        if (_active) CreateRunnerLocked(plugin);
                    }
                    plugin.Log.Add((old == null ? "installed version " : "updated to version ") + manifest.Version);
                    Reconcile();
                    return Info(plugin, ButtonCounts());
                }
                finally
                {
                    TryDeleteDirectory(staging);
                }
            }
            finally { _manage.Release(); }
        }

        private (string folder, PluginManifest manifest) Unpack(Stream package, string staging)
        {
            var folder = PluginPackage.Extract(package, staging, _options.Package);
            var manifest = PluginManifest.Load(folder);
            if (!PluginManifest.IsSafeId(manifest.Uuid))
                throw new LocalizedException("O identificador do plugin não é válido (letras, números, ponto, hífen e sublinhado).");
            if (!manifest.Actions.Any(a => a.SupportsKeys || a.SupportsDial))
                throw new LocalizedException("Este plugin não tem ações para teclas nem para dials.");
            if (manifest.Runtime == PluginRuntime.Node && LooksBinary(manifest.EntryPoint))
                throw PluginManifest.Protected();
            return (folder, manifest);
        }

        // Codigo JavaScript e texto: bytes zero no comeco indicam um arquivo cifrado.
        private static bool LooksBinary(string path)
        {
            using var stream = File.OpenRead(path);
            var head = new byte[4096];
            var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return head.AsSpan(0, read).IndexOf((byte)0) >= 0;
        }

        /// <summary>False se o plugin nao esta instalado. Apaga tambem as configuracoes dele.</summary>
        public async Task<bool> UninstallAsync(string id)
        {
            await _manage.WaitAsync().ConfigureAwait(false);
            try
            {
                var plugin = Find(id);
                if (plugin == null) return false;
                await RemoveRunnerAsync(plugin).ConfigureAwait(false);

                var aside = Path.Combine(_pluginsDir, ".old-" + Guid.NewGuid().ToString("N"));
                try
                {
                    if (Directory.Exists(plugin.Folder)) Move(plugin.Folder, aside);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Could not uninstall plugin {Plugin}", plugin.Id);
                    lock (_lock)
                        if (_active) CreateRunnerLocked(plugin);
                    Reconcile();
                    throw new LocalizedException("Não foi possível gravar o plugin. Feche o que estiver usando a pasta dele e tente de novo.");
                }
                TryDeleteDirectory(aside);

                var store = Store(plugin.Id);
                lock (_reconcileLock)
                lock (_lock)
                {
                    _installed.Remove(plugin.Id);
                    _stores.Remove(plugin.Id);
                    store.Delete();
                    if (_config.Disabled.RemoveAll(d => d.Equals(plugin.Id, StringComparison.OrdinalIgnoreCase)) > 0)
                        SaveLocked();
                }
                Reconcile();
                return true;
            }
            finally { _manage.Release(); }
        }

        public async Task<bool> SetPluginEnabledAsync(string id, bool enabled)
        {
            await _manage.WaitAsync().ConfigureAwait(false);
            try
            {
                var plugin = Find(id);
                if (plugin == null) return false;
                lock (_lock)
                {
                    if (IsDisabledLocked(plugin.Id) != enabled) return true;
                    if (enabled) _config.Disabled.RemoveAll(d => d.Equals(plugin.Id, StringComparison.OrdinalIgnoreCase));
                    else _config.Disabled.Add(plugin.Id);
                    SaveLocked();
                }
                // Recriar a fila espera o processo parar antes de responder.
                await RemoveRunnerAsync(plugin).ConfigureAwait(false);
                lock (_lock)
                    if (_active) CreateRunnerLocked(plugin);
                Reconcile();
                return true;
            }
            finally { _manage.Release(); }
        }

        // ---- Perfis que vem com o plugin (ver PluginBundledProfiles) ----

        /// <summary>
        /// Instala (pelo usuario, no PC) um perfil que veio com o plugin, como perfis novos, e
        /// devolve o id da primeira pagina. Ja instalado e inteiro, so devolve o id. Um plugin
        /// nunca instala nada sozinho. Null se o plugin nao esta instalado.
        /// </summary>
        public async Task<string?> InstallProfileAsync(string id, string name)
        {
            await _manage.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!Enabled) throw new LocalizedException("Ative os plugins (experimental) antes de instalar um plugin.");
                var plugin = Find(id);
                if (plugin == null) return null;
                var manifest = plugin.Manifest;
                var declared = manifest?.Profiles.FirstOrDefault(p => p.Name == name);
                if (manifest == null || declared == null)
                    throw new LocalizedException("Este plugin não tem esse perfil.");

                var store = Store(plugin.Id);
                if (InstalledProfile(store, name) is { } existing)
                {
                    lock (_lock) plugin.RequestedProfiles.Remove(name);
                    return existing.Pages[0];
                }

                var file = PluginBundledProfiles.Locate(manifest, declared)
                    ?? throw new LocalizedException("Não foi possível ler este perfil do plugin.");
                var layout = _profiles.GetLayout();
                var content = await Task.Run(() => PluginBundledProfiles.Read(manifest, plugin.Id, file,
                    layout.Rows, layout.Columns)).ConfigureAwait(false);
                if (content.Pages.Count == 0) throw new LocalizedException("Não foi possível ler este perfil do plugin.");

                // As configuracoes antes dos perfis: o botao ja aparece para o plugin com elas.
                foreach (var instance in content.Instances)
                {
                    var context = PluginDataStore.Context(instance.ButtonId, "tap", plugin.Id, instance.ActionUuid);
                    store.Ensure(context, instance.ButtonId, "tap", instance.ActionUuid);
                    store.SetSettings(context, instance.Settings);
                    store.SetState(context, instance.State);
                }
                store.SetBundled(name, new PluginDataStore.Bundled
                {
                    Pages = content.Pages,
                    All = content.Profiles.Select(p => p.Id).ToList(),
                });
                store.Flush();
                foreach (var profile in content.Profiles) _profiles.SaveProfile(profile);

                lock (_lock) plugin.RequestedProfiles.Remove(name);
                plugin.Log.Add($"profile installed: {name} ({content.Profiles.Count} pages and folders, " +
                               $"{content.Skipped} kinds of action left without an action)");
                Reconcile();
                await _send("ReceiveDeckUpdate", new { profileId = (string?)null }).ConfigureAwait(false);
                return content.Pages[0];
            }
            finally { _manage.Release(); }
        }

        // Instalado = todas as paginas que o DroidDeck criou ainda existem.
        private PluginDataStore.Bundled? InstalledProfile(PluginDataStore store, string name) =>
            store.GetBundled(name) is { Pages.Count: > 0 } bundled
            && bundled.Pages.All(page => _profiles.GetProfile(page) != null)
                ? bundled : null;

        // switchToProfile de um plugin rodando: so os perfis que o manifest dele declara e que o
        // usuario instalou. O nome nunca e comparado com os perfis do usuario, e o plugin nao
        // recebe resposta nenhuma. Devolve por que nao trocou (texto para o log).
        private string? SwitchProfile(string pluginId, string? name, int? page)
        {
            var plugin = Find(pluginId);
            if (plugin?.Manifest == null || !_active) return "the plugin is not available";
            if (name != null && !plugin.Manifest.Profiles.Any(p => p.Name == name))
                return "plugins can only switch to the profiles listed in their own manifest";

            string? target = null;
            if (name != null)
            {
                if (InstalledProfile(Store(plugin.Id), name) is not { } bundled)
                {
                    lock (_lock) plugin.RequestedProfiles.Add(name);
                    return $"the profile \"{name}\" is not installed; the user installs it in the Plugins screen on the PC";
                }
                var index = page ?? 0;
                if (index < 0 || index >= bundled.Pages.Count) return "the profile does not have that page";
                target = bundled.Pages[index];
            }

            lock (_lock)
            {
                var now = Environment.TickCount64;
                if (plugin.SwitchedAt is { } last && now - last < _options.ProfileSwitchInterval.TotalMilliseconds)
                    return "too many profile switches";
                plugin.SwitchedAt = now;
            }
            _ = _send(ProfileSwitchEvent, new PluginProfileSwitch(plugin.Id, target));
            return null;
        }

        private IReadOnlyList<PluginProfileInfo> ProfileInfos(Installed plugin)
        {
            if (plugin.Manifest is not { Profiles.Count: > 0 } manifest) return Array.Empty<PluginProfileInfo>();
            var store = Store(plugin.Id);
            return manifest.Profiles.Select(p =>
            {
                var installed = InstalledProfile(store, p.Name) != null;
                bool requested;
                lock (_lock) requested = !installed && plugin.RequestedProfiles.Contains(p.Name);
                return new PluginProfileInfo(p.Name, installed, requested);
            }).ToList();
        }

        // ---- Tela de configuracao (Property Inspector) ----

        /// <summary>
        /// Abre a tela de configuracao da acao de um botao SALVO. O que vale e o que esta no
        /// perfil; <paramref name="pluginId"/> e <paramref name="actionId"/> sao o que o editor
        /// mostra, para nao abrir a tela de outra coisa se ele estiver atrasado.
        /// </summary>
        /// <param name="configuratorPort">Porta do configurador, o unico que pode por a tela num iframe.</param>
        public async Task<PluginInspectorOpened> OpenInspectorAsync(string buttonId, string slot,
            string pluginId, string actionId, int configuratorPort)
        {
            await _manage.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!Enabled || !_active)
                    throw new PluginInspectorException(400, "Ative os plugins (experimental) antes de abrir a tela de um plugin.");
                await _inspectors.EnsureStartedAsync().ConfigureAwait(false);
                // Sob o mesmo lock da passada pelos perfis: ela nao fecha a sessao recem-criada
                // por estar olhando uma lista antiga.
                lock (_reconcileLock)
                {
                    Reconcile();
                    var found = PluginSlots(_profiles.GetProfiles())
                        .FirstOrDefault(f => f.Button.Id == buttonId && f.Slot == slot);
                    if (found == null
                        || !Parameter(found.Action, PluginParameter).Equals(pluginId, StringComparison.OrdinalIgnoreCase)
                        || Parameter(found.Action, ActionParameter) != actionId)
                        throw new PluginInspectorException(404, "Salve o botão antes de abrir a tela de configuração dele.");

                    var savedPlugin = Parameter(found.Action, PluginParameter);
                    Installed? plugin;
                    PluginRunner? runner;
                    bool disabled;
                    lock (_lock)
                    {
                        _installed.TryGetValue(savedPlugin, out plugin);
                        runner = plugin?.Runner;
                        disabled = plugin != null && IsDisabledLocked(plugin.Id);
                    }
                    var action = plugin?.Manifest?.Action(actionId);
                    if (plugin?.Manifest == null || runner == null || disabled || action == null || !Runs(action, found)
                        || (found.ParentSlot != null && !action.SupportedInMultiActions))
                        throw new PluginInspectorException(400, "O plugin ou a ação deste botão não está disponível.");
                    var entry = PluginInspectorFiles.Entry(plugin.Manifest.Folder, action.PropertyInspectorPath)
                        ?? throw new PluginInspectorException(400, "Esta ação não tem uma tela de configuração que o DroidDeck consiga abrir.");

                    var options = HostOptions(null);
                    var session = _inspectors.Create(new PluginInspectorSpec(plugin.Id,
                            PluginDataStore.Context(buttonId, slot, plugin.Id, actionId), actionId,
                            plugin.Manifest.Folder, entry, runner, options.Device.Id,
                            PluginHost.RegistrationInfo(plugin.Manifest, options), configuratorPort))
                        ?? throw new PluginInspectorException(429, "Há telas de configuração demais abertas. Feche uma e tente de novo.");
                    return new PluginInspectorOpened(session.Id, _inspectors.Url(session));
                }
            }
            finally { _manage.Release(); }
        }

        /// <summary>True enquanto a sessao existe.</summary>
        public bool InspectorIsOpen(string sessionId) => _inspectors.FindById(sessionId) != null;

        public bool CloseInspector(string sessionId) => _inspectors.Close(sessionId);

        /// <summary>Reinicia o plugin e zera a contagem de falhas.</summary>
        public bool Restart(string id)
        {
            var plugin = Find(id);
            if (plugin == null) return false;
            _inspectors.ClosePlugin(plugin.Id);
            plugin.Runner?.Restart();
            return true;
        }

        /// <summary>Linhas recentes e o fim do log que o proprio plugin escreve. Null se nao instalado.</summary>
        public (IReadOnlyList<string> lines, IReadOnlyList<string> pluginLog)? Logs(string id)
        {
            var plugin = Find(id);
            if (plugin == null) return null;
            return (plugin.Log.Lines, PluginLogFiles.Tail(plugin.Folder, 100));
        }

        public PluginOverview Overview()
        {
            var enabled = Enabled;
            // Com o recurso desligado nem o "node --version" roda.
            var node = enabled ? _services.Node.Locate() : null;
            return new PluginOverview(true, enabled,
                enabled ? new PluginNodeInfo(node != null, node?.Version) : null, List());
        }

        public IReadOnlyList<PluginInfo> List()
        {
            List<Installed> installed;
            lock (_lock)
            {
                LoadLocked();
                installed = _installed.Values.ToList();
            }
            var counts = ButtonCounts();
            return installed.Select(p => Info(p, counts))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private Dictionary<string, int> ButtonCounts() =>
            PluginSlots(_profiles.GetProfiles())
                .GroupBy(f => Parameter(f.Action, PluginParameter), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(f => f.Button.Id).Distinct().Count(), StringComparer.OrdinalIgnoreCase);

        private PluginInfo Info(Installed plugin, Dictionary<string, int> buttons)
        {
            bool disabled, active;
            PluginRunner? runner;
            lock (_lock)
            {
                disabled = IsDisabledLocked(plugin.Id);
                runner = plugin.Runner;
                active = _config.Enabled;
            }
            var manifest = plugin.Manifest;
            var status = manifest == null ? PluginStatus.Unsupported
                : !active || disabled || runner == null ? PluginStatus.Disabled
                : runner.Status;
            var error = plugin.LoadError ?? runner?.Error;
            var icons = plugin.Icons?.Value;
            var actions = manifest?.Actions.Select(a => new PluginActionInfo(
                a.Uuid, a.Name, a.Tooltip, icons?.actions.GetValueOrDefault(a.Uuid), a.Controllers,
                a.SupportsKeys, a.PropertyInspectorPath != null, a.VisibleInActionsList, a.StateCount,
                a.SupportedInMultiActions, a.States.Select(s => s.Name ?? "").ToList(), a.SupportsDial)).ToList()
                ?? new List<PluginActionInfo>();
            return new PluginInfo(plugin.Id, manifest?.Name ?? plugin.Id, manifest?.Version ?? "",
                manifest?.Author ?? "", manifest?.Description ?? "",
                manifest == null ? null : manifest.Runtime == PluginRuntime.Node ? "node" : "native",
                manifest?.Runtime == PluginRuntime.Node ? PluginRunner.RequiredNode(manifest) : null,
                !disabled, status, error?.ToString(), buttons.GetValueOrDefault(plugin.Id), icons?.plugin, actions,
                ProfileInfos(plugin));
        }

        // ---- Arquivos ----

        private Installed? Find(string id)
        {
            lock (_lock)
            {
                LoadLocked();
                return _installed.GetValueOrDefault(id);
            }
        }

        private void LoadLocked()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var file = Path.Combine(_dataDir, "plugins.json");
                if (File.Exists(file))
                    _config = JsonSerializer.Deserialize<Config>(File.ReadAllText(file), Json) ?? new Config();
                _config.Disabled ??= new List<string>();
            }
            catch (Exception ex)
            {
                // Na duvida, desligado.
                _logger.LogWarning(ex, "plugins.json is unreadable; plugins stay off");
                _config = new Config();
            }

            if (!Directory.Exists(_pluginsDir)) return;
            foreach (var directory in Directory.GetDirectories(_pluginsDir))
            {
                var name = Path.GetFileName(directory);
                // Sobras de uma instalacao interrompida.
                if (name.StartsWith(".staging-") || name.StartsWith(".old-")) TryDeleteDirectory(directory);
                else if (name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) &&
                         PluginManifest.IsSafeId(name[..^Suffix.Length]))
                    _installed[name[..^Suffix.Length]] = Load(directory, name[..^Suffix.Length]);
            }
        }

        private Installed Load(string folder, string id)
        {
            var plugin = new Installed { Id = id, Folder = folder };
            try
            {
                var manifest = PluginManifest.Load(folder);
                if (!manifest.Uuid.Equals(id, StringComparison.OrdinalIgnoreCase))
                    throw new PluginManifestException("O identificador do plugin não confere com o nome da pasta.");
                plugin.Manifest = manifest;
                plugin.Icons = new(() => (
                    PluginImages.FromManifest(manifest.Icon, manifest.Folder),
                    manifest.Actions.Take(100).ToDictionary(a => a.Uuid,
                        a => PluginImages.FromManifest(a.Icon, manifest.Folder))));
            }
            catch (Exception ex)
            {
                plugin.LoadError = ex is LocalizedException localized
                    ? localized.Text : new L.Text("O plugin falhou: {error}", ("error", ex.Message));
                plugin.Log.Add("could not load: " + ex.Message);
            }
            return plugin;
        }

        private void SaveLocked()
        {
            var file = Path.Combine(_dataDir, "plugins.json");
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_config, Json));
            File.Move(file + ".tmp", file, overwrite: true);
        }

        private bool IsDisabledLocked(string id) => _config.Disabled.Contains(id, StringComparer.OrdinalIgnoreCase);

        private string DataFile(string id) =>
            Path.Combine(_dataDir, "PluginData", id.ToLowerInvariant() + ".json");

        private bool HasStore(string id)
        {
            lock (_lock) return _stores.ContainsKey(id);
        }

        internal PluginDataStore Store(string id)
        {
            lock (_lock) return StoreLocked(id);
        }

        private PluginDataStore StoreLocked(string id) =>
            _stores.TryGetValue(id, out var store)
                ? store
                : _stores[id] = new PluginDataStore(DataFile(id), _logger, _options.SaveDelay);

        /// <summary>O antivirus (ou o processo que acabou de sair) pode segurar a pasta por instantes.</summary>
        private static void Move(string from, string to)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
                {
                    Thread.Sleep(100 * attempt);
                }
            }
        }

        private void TryDeleteDirectory(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fica para a proxima vez.
                _logger.LogWarning(ex, "Could not delete {Directory}", directory);
            }
        }

        /// <summary>Arquivo temporario para receber o envio de um pacote. Some ao fechar.</summary>
        public FileStream CreateUploadFile()
        {
            var directory = Path.Combine(_dataDir, "Plugins");
            Directory.CreateDirectory(directory);
            return new FileStream(Path.Combine(directory, $".upload-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        }
    }
}
