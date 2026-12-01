using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DroidDeck.Plugins
{
    public sealed record PluginDevice(string Id, string Name, int Columns, int Rows, int Type);

    public sealed class PluginHostOptions
    {
        public PluginDevice Device { get; init; } = new("droiddeck-virtual", "DroidDeck", 5, 3, 0);

        /// <summary>
        /// Versao do Stream Deck que o host diz ser. O SDK 3.x recusa conectar abaixo de 7.1
        /// (e exige o mesmo em Software.MinimumVersion no manifest).
        /// </summary>
        public string ApplicationVersion { get; init; } = "7.1.0.0";

        public string Language { get; init; } = "en";

        /// <summary>node.exe a usar; null procura no PATH.</summary>
        public string? NodePath { get; init; }

        public int MaxMessageBytes { get; init; } = 4 * 1024 * 1024;
        /// <summary>Configuracoes de uma instancia (em JSON). Acima disso, o setSettings e ignorado.</summary>
        public int MaxSettingsBytes { get; init; } = 64 * 1024;
        public int MaxGlobalSettingsBytes { get; init; } = 256 * 1024;
        /// <summary>Um sendToPropertyInspector maior que isso e ignorado.</summary>
        public int MaxInspectorPayloadBytes { get; init; } = 256 * 1024;
        /// <summary>Um setImage maior que isso e ignorado.</summary>
        public int MaxImageChars { get; init; } = 700 * 1024;
        /// <summary>Um setFeedback maior que isso e ignorado.</summary>
        public int MaxFeedbackBytes { get; init; } = 1024 * 1024;
        /// <summary>Soma das imagens que um dial guarda do setFeedback.</summary>
        public int MaxDialImageChars { get; init; } = 2 * 1024 * 1024;
        /// <summary>
        /// Mensagens por segundo que o host le de um plugin (com folga para rajadas). Acima disso
        /// a leitura espera: um plugin em loop nao ocupa um nucleo do PC.
        /// </summary>
        public int MessagesPerSecond { get; init; } = 200;
        public int MessageBurst { get; init; } = 1000;
        public TimeSpan RegistrationTimeout { get; init; } = TimeSpan.FromSeconds(15);
        /// <summary>Quanto uma conexao pode ficar sem mandar o registro.</summary>
        public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    }

    /// <summary>Retrato de uma instancia de acao: o que uma tecla do deck mostraria.</summary>
    /// <param name="Title">Titulo definido pelo plugin para o estado atual; null = o padrao.</param>
    /// <param name="Image">
    /// null = imagem do manifest. Senao, um data URI, um SVG ou o caminho absoluto de um arquivo
    /// dentro da pasta do plugin. E conteudo do plugin: quem desenhar deve tratar como nao confiavel.
    /// </param>
    public sealed record PluginActionSnapshot(
        string Context, string ActionUuid, int Column, int Row,
        string? Title, string? Image, int State, JsonObject Settings)
    {
        /// <summary>A tela do dial; null numa tecla.</summary>
        public PluginDialState? Dial { get; init; }
    }

    /// <summary>
    /// O que o plugin mudou na tela de um dial. Imutavel: cada mudanca cria outro. Items tem,
    /// por chave do layout, o que veio do setFeedback por cima da definicao.
    /// </summary>
    public sealed record PluginDialState(
        PluginLayout Layout, IReadOnlyDictionary<string, PluginItemProps> Items, PluginDialTriggers? Triggers)
    {
        public static PluginDialState Of(PluginLayout layout, PluginDialTriggers? triggers) =>
            new(layout, new Dictionary<string, PluginItemProps>(), triggers);

        /// <summary>As propriedades de um item agora.</summary>
        public PluginItemProps Props(PluginLayoutItem item) => item.Props.Merge(Items.GetValueOrDefault(item.Key));
    }

    public enum PluginFeedback { Ok, Alert }

    /// <summary>
    /// Roda um plugin do Stream Deck e faz o papel do aplicativo da Elgato (so o protocolo).
    /// Um host por processo de plugin. As configuracoes ficam so em memoria; quem usa
    /// (<see cref="PluginManager"/>) decide onde guardar. Os eventos disparam em threads do pool.
    /// </summary>
    public sealed class PluginHost : IAsyncDisposable
    {
        private const string RegisterEvent = "registerPlugin";
        private const int TargetSoftwareOnly = 2;
        private const int MaxLogEntryChars = 2000;
        private const int MaxLogEntries = 500;
        private const int MaxTitleChars = 256;
        private const int MaxRetired = 256;
        private const int MaxUnsupportedNames = 50;
        private const int MaxFeedbackKeys = 64;
        private const int MaxCachedLayouts = 16;

        private sealed class Instance
        {
            public required string Context;
            public required PluginManifestAction Action;
            public required int Column;
            public required int Row;
            public required string?[] Titles;
            public required string?[] Images;
            public bool InMultiAction;
            /// <summary>Num dial (controller "Encoder"); null numa tecla.</summary>
            public PluginDialState? Dial;
            public int State;
            public JsonObject Settings = new();
            public JsonObject Resources = new();

            public PluginActionSnapshot Snapshot() => new(Context, Action.Uuid, Column, Row,
                Titles[State], Images[State], State, Clone(Settings)) { Dial = Dial };
        }

        private readonly PluginManifest _manifest;
        private readonly PluginHostOptions _options;
        private readonly IPluginLauncher _launcher;
        private readonly object _gate = new();
        private readonly Dictionary<string, Instance> _instances = new();
        // Instancias que ja sairam da tecla: um setSettings atrasado (ou mandado no proprio
        // onWillDisappear) ainda e guardado.
        private readonly Dictionary<string, Instance> _retired = new();
        private readonly Queue<string> _retiredOrder = new();
        private readonly HashSet<string> _unsupported = new();
        // Layouts de arquivo ja lidos (null = recusado): um plugin que troca de layout sem
        // parar nao le o disco a cada vez.
        private readonly Dictionary<string, PluginLayout?> _layouts = new(StringComparer.Ordinal);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Queue<string> _log = new();
        private long _lastReceived = Environment.TickCount64;
        private double _tokens;
        private long _refilled = Environment.TickCount64;
        // A grade pode mudar com o plugin rodando.
        private PluginDevice _device;
        // Segredo desta execucao: vai como -pluginUUID e volta no registro.
        private readonly string _pluginUuid = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        private JsonObject _globalSettings = new();
        private PluginSocketServer? _server;
        private IPluginProcess? _process;
        private bool _started;

        public PluginHost(PluginManifest manifest, PluginHostOptions? options = null, IPluginLauncher? launcher = null)
        {
            _manifest = manifest;
            _options = options ?? new PluginHostOptions();
            _device = _options.Device;
            _launcher = launcher ?? new SystemPluginLauncher();
            _tokens = _options.MessageBurst;
        }

        public event Action<PluginActionSnapshot>? InstanceChanged;
        /// <summary>setSettings aceito (mesmo de uma instancia que ja saiu): contexto e copia.</summary>
        public event Action<string, JsonObject>? SettingsChanged;
        /// <summary>setResources aceito (ver <see cref="PluginResources"/>): contexto e copia.</summary>
        public event Action<string, JsonObject>? ResourcesChanged;
        public event Action<JsonObject>? GlobalSettingsChanged;
        public event Action<string, PluginFeedback>? Feedback;
        /// <summary>
        /// switchToProfile: nome (null = voltar ao anterior) e pagina. Quem usa decide se o
        /// plugin pode.
        /// </summary>
        public event Action<string?, int?>? ProfileSwitchRequested;
        /// <summary>O host so avisa; quem abre (ou nao) e quem usa.</summary>
        public event Action<string>? OpenUrlRequested;
        /// <summary>sendToPropertyInspector de uma instancia visivel: contexto, acao e conteudo.</summary>
        public event Action<string, string, JsonNode?>? InspectorMessage;
        public event Action<string>? Logged;
        /// <summary>Cada mensagem do protocolo, crua: (true = do plugin para o host, JSON).</summary>
        public event Action<bool, string>? MessageTraced;
        public event Action? Disconnected;

        /// <summary>
        /// Completa quando um plugin ja registrado para de responder: a conexao caiu ou o
        /// processo terminou.
        /// </summary>
        public Task Ended => _ended.Task;

        /// <summary>Environment.TickCount64 da ultima mensagem recebida do plugin.</summary>
        public long LastReceived => Interlocked.Read(ref _lastReceived);

        /// <summary>Codigo de saida do processo, se ele ja terminou.</summary>
        public int? ExitCode => _process is { Exited.IsCompletedSuccessfully: true } p ? p.Exited.Result : null;

        public int Port => _server?.Port ?? 0;

        /// <summary>Ultimas linhas de log: do host, do stdout/stderr e do logMessage do plugin.</summary>
        public IReadOnlyList<string> RecentLog
        {
            get { lock (_log) return _log.ToArray(); }
        }

        public JsonObject GlobalSettings
        {
            get { lock (_gate) return Clone(_globalSettings); }
            set { lock (_gate) _globalSettings = Clone(value); }
        }

        public PluginActionSnapshot? GetInstance(string context)
        {
            lock (_gate) return _instances.TryGetValue(context, out var i) ? i.Snapshot() : null;
        }

        /// <summary>Sobe o WebSocket, inicia o processo e espera o registro.</summary>
        public async Task StartAsync(CancellationToken cancellation = default)
        {
            if (_started) throw new InvalidOperationException("a PluginHost can only be started once");
            _started = true;

            var fileName = _manifest.Runtime == PluginRuntime.Native
                ? _manifest.EntryPoint
                : _options.NodePath ?? SystemPluginLauncher.FindNode()
                    ?? throw new InvalidOperationException("node.exe was not found in PATH");

            _server = new PluginSocketServer(RegisterEvent, _pluginUuid, _options.MaxMessageBytes,
                _options.HandshakeTimeout, HandleMessageAsync, Log);
            var server = _server;
            server.OnRegistered = () => SendAsync(new JsonObject
            {
                ["event"] = "deviceDidConnect",
                ["device"] = _device.Id,
                ["deviceInfo"] = DeviceInfo(),
            });

            try
            {
                await server.StartAsync(cancellation).ConfigureAwait(false);

                var arguments = new List<string>();
                if (_manifest.Runtime == PluginRuntime.Node) arguments.Add(_manifest.EntryPoint);
                arguments.AddRange(new[]
                {
                    "-port", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "-pluginUUID", _pluginUuid,
                    "-registerEvent", RegisterEvent,
                    "-info", RegistrationInfo(_manifest, _options),
                });
                // O SDK le manifest.json, traducoes e logs a partir da pasta de trabalho.
                _process = _launcher.Launch(new PluginLaunchRequest(fileName, arguments, _manifest.Folder),
                    text => Log("plugin output: " + text.TrimEnd()));

                var timeout = Task.Delay(_options.RegistrationTimeout, cancellation);
                var first = await Task.WhenAny(server.Registered, _process.Exited, timeout).ConfigureAwait(false);
                if (!server.Registered.IsCompletedSuccessfully)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var reason = first == _process.Exited
                        ? $"the plugin exited with code {await _process.Exited.ConfigureAwait(false)} before registering"
                        : "the plugin did not register in time";
                    // Da tempo de o stderr chegar: e nele que o motivo costuma estar.
                    await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);
                    throw new InvalidOperationException(reason + Environment.NewLine + string.Join(Environment.NewLine, RecentLog));
                }
            }
            catch
            {
                await DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _ = WatchAsync(server.Disconnected, _process!.Exited);
        }

        private async Task WatchAsync(Task disconnected, Task exited)
        {
            var first = await Task.WhenAny(disconnected, exited).ConfigureAwait(false);
            // Quando o processo cai, a conexao cai junto: um instante para o codigo de saida.
            if (first == disconnected) await Task.WhenAny(exited, Task.Delay(200)).ConfigureAwait(false);
            _ended.TrySetResult();
            Raise(() => Disconnected?.Invoke());
        }

        /// <summary>Coloca uma acao numa tecla e avisa o plugin. Devolve o contexto da instancia.</summary>
        /// <param name="context">Identificador estavel da instancia; null = um novo, aleatorio.</param>
        /// <param name="inMultiAction">Passo de multi-acao: o plugin nao recebe coordenadas.</param>
        public async Task<string> WillAppearAsync(string actionUuid, int column, int row,
            JsonObject? settings = null, int state = 0, string? context = null, bool inMultiAction = false,
            JsonObject? resources = null, bool dial = false)
        {
            var action = _manifest.Actions.FirstOrDefault(a => a.Uuid == actionUuid)
                ?? throw new ArgumentException($"unknown action '{actionUuid}'", nameof(actionUuid));
            if (state < 0 || state >= action.StateCount) throw new ArgumentOutOfRangeException(nameof(state));

            var screen = !dial ? null : PluginDialState.Of(
                LoadLayout(action.Encoder.Layout ?? PluginLayout.Default) ?? LoadLayout(PluginLayout.Default)!,
                action.Encoder.Triggers);
            var instance = new Instance
            {
                Dial = screen,
                Context = context ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                Action = action,
                Column = column,
                Row = row,
                InMultiAction = inMultiAction,
                State = state,
                Settings = settings == null ? new JsonObject() : Clone(settings),
                Resources = resources == null ? new JsonObject() : Clone(resources),
                Titles = new string?[action.StateCount],
                Images = new string?[action.StateCount],
            };
            JsonObject message;
            lock (_gate)
            {
                _instances.Add(instance.Context, instance);
                _retired.Remove(instance.Context);
                message = ActionMessage("willAppear", instance);
            }
            await SendAsync(message).ConfigureAwait(false);
            return instance.Context;
        }

        /// <summary>
        /// Tira a instancia da tecla. Titulo, imagem e estado que chegarem depois sao ignorados;
        /// um setSettings atrasado ainda vale (ver <see cref="SettingsChanged"/>).
        /// </summary>
        public Task WillDisappearAsync(string context)
        {
            JsonObject message;
            lock (_gate)
            {
                var instance = Require(context);
                message = ActionMessage("willDisappear", instance);
                _instances.Remove(context);
                _retired[context] = instance;
                _retiredOrder.Enqueue(context);
                while (_retiredOrder.Count > MaxRetired)
                {
                    var oldest = _retiredOrder.Dequeue();
                    if (!_retiredOrder.Contains(oldest)) _retired.Remove(oldest);
                }
            }
            return SendAsync(message);
        }

        /// <param name="desiredState">
        /// userDesiredState de um passo de multi-acao: o estado que o usuario escolheu. So vai
        /// numa multi-acao, e so para acoes com mais de um estado.
        /// </param>
        /// <remarks>Num dial, apertar e o dialDown.</remarks>
        public Task KeyDownAsync(string context, int? desiredState = null)
        {
            JsonObject message;
            lock (_gate)
            {
                var instance = Require(context);
                message = instance.Dial != null
                    ? DialMessage("dialDown", instance)
                    : KeyMessage("keyDown", instance, desiredState);
            }
            return SendAsync(message);
        }

        /// <summary>
        /// Solta a tecla. Numa acao de dois estados sem DisableAutomaticStates o host alterna o
        /// estado, como o aplicativo da Elgato: um setState do plugin que chegar depois vale mais.
        /// Num passo de multi-acao o host nao alterna: so o plugin muda o estado. Num dial e o
        /// dialUp, sem alternar nada.
        /// </summary>
        public async Task KeyUpAsync(string context, int? desiredState = null)
        {
            JsonObject message;
            PluginActionSnapshot? toggled = null;
            lock (_gate)
            {
                var instance = Require(context);
                message = instance.Dial != null
                    ? DialMessage("dialUp", instance)
                    : KeyMessage("keyUp", instance, desiredState);
                if (instance.Dial == null && instance.Action.StateCount == 2 && !instance.Action.DisableAutomaticStates
                    && !instance.InMultiAction)
                {
                    instance.State ^= 1;
                    toggled = instance.Snapshot();
                }
            }
            if (toggled != null) Raise(() => InstanceChanged?.Invoke(toggled));
            await SendAsync(message).ConfigureAwait(false);
        }

        private JsonObject KeyMessage(string name, Instance instance, int? desiredState)
        {
            var message = ActionMessage(name, instance);
            if (instance.InMultiAction && instance.Action.StateCount > 1)
                ((JsonObject)message["payload"]!)["userDesiredState"] =
                    Math.Clamp(desiredState ?? 0, 0, instance.Action.StateCount - 1);
            return message;
        }

        private PluginLayout? LoadLayout(string name)
        {
            if (PluginLayout.IsBuiltIn(name)) return PluginLayout.Load(name, _manifest.Folder, out _);
            PluginLayout? layout;
            string? error;
            lock (_layouts)
            {
                if (_layouts.TryGetValue(name, out layout)) return layout;
                layout = PluginLayout.Load(name, _manifest.Folder, out error);
                if (_layouts.Count >= MaxCachedLayouts) _layouts.Clear();
                _layouts[name] = layout;
            }
            if (layout == null) Log($"layout '{(name.Length > 80 ? name[..80] : name)}' refused: {error}");
            return layout;
        }

        // ---- Dial (Stream Deck +) ----

        /// <summary>dialRotate: ticks positivos no sentido horario.</summary>
        public Task DialRotateAsync(string context, int ticks, bool pressed) =>
            SendDialAsync("dialRotate", context, payload =>
            {
                payload["pressed"] = pressed;
                payload["ticks"] = ticks;
            });

        /// <summary>touchTap, com a posicao na fatia de 200 x 100 do dial.</summary>
        public Task TouchTapAsync(string context, int x, int y, bool hold) =>
            SendDialAsync("touchTap", context, payload =>
            {
                payload["hold"] = hold;
                payload["tapPos"] = new JsonArray(x, y);
            });

        private Task SendDialAsync(string name, string context, Action<JsonObject> extra)
        {
            JsonObject message;
            lock (_gate)
            {
                var instance = Require(context);
                if (instance.Dial == null) throw new ArgumentException("not a dial", nameof(context));
                message = DialMessage(name, instance, extra);
            }
            return SendAsync(message);
        }

        // O EncoderPayload dos tipos oficiais: sem state nem isInMultiAction.
        private JsonObject DialMessage(string name, Instance instance, Action<JsonObject>? extra = null)
        {
            var message = ActionMessage(name, instance);
            var payload = (JsonObject)message["payload"]!;
            payload.Remove("state");
            payload.Remove("isInMultiAction");
            extra?.Invoke(payload);
            return message;
        }

        // ---- Property Inspector (ver PluginInspectorServer) ----

        /// <summary>propertyInspectorDidAppear / DidDisappear. Sem a instancia, nao faz nada.</summary>
        public Task InspectorVisibilityAsync(string context, bool visible) => SendForInstanceAsync(context,
            instance => InspectorEnvelope(visible ? "propertyInspectorDidAppear" : "propertyInspectorDidDisappear",
                instance));

        /// <summary>sendToPlugin vindo do Property Inspector, sempre com o contexto real.</summary>
        public Task SendFromInspectorAsync(string context, JsonNode? payload) => SendForInstanceAsync(context,
            instance =>
            {
                var message = InspectorEnvelope("sendToPlugin", instance);
                message["payload"] = payload?.DeepClone();
                return message;
            });

        /// <summary>
        /// As configuracoes mudaram no Property Inspector: o plugin recebe didReceiveSettings sem
        /// id (e assim que o SDK dispara onDidReceiveSettings).
        /// </summary>
        public Task ReceiveSettingsAsync(string context, JsonObject settings) => SendForInstanceAsync(context,
            instance =>
            {
                instance.Settings = Clone(settings);
                return ActionMessage("didReceiveSettings", instance);
            });

        /// <summary>Os recursos mudaram no Property Inspector: didReceiveResources sem id.</summary>
        public Task ReceiveResourcesAsync(string context, JsonObject resources) => SendForInstanceAsync(context,
            instance =>
            {
                instance.Resources = Clone(resources);
                return ActionMessage("didReceiveResources", instance);
            });

        /// <summary>O mesmo para as configuracoes globais.</summary>
        public Task ReceiveGlobalSettingsAsync(JsonObject settings)
        {
            lock (_gate) _globalSettings = Clone(settings);
            return SendAsync(new JsonObject
            {
                ["event"] = "didReceiveGlobalSettings",
                ["payload"] = new JsonObject { ["settings"] = Clone(settings) },
            });
        }

        // ---- Eventos do sistema ----

        /// <summary>
        /// A grade do deck mudou: deviceDidChange. Sem mudanca, nada e enviado. O deck do
        /// DroidDeck existe enquanto o servidor roda, entao nao ha deviceDidDisconnect.
        /// </summary>
        public Task DeviceChangedAsync(PluginDevice device)
        {
            JsonObject message;
            lock (_gate)
            {
                if (device == _device) return Task.CompletedTask;
                _device = device;
                message = new JsonObject
                {
                    ["event"] = "deviceDidChange",
                    ["device"] = device.Id,
                    ["deviceInfo"] = DeviceInfo(device),
                };
            }
            return SendAsync(message);
        }

        /// <summary>applicationDidLaunch / applicationDidTerminate, com o nome que o manifest declarou.</summary>
        public Task ApplicationAsync(string application, bool launched) => SendAsync(new JsonObject
        {
            ["event"] = launched ? "applicationDidLaunch" : "applicationDidTerminate",
            ["payload"] = new JsonObject { ["application"] = application },
        });

        public Task SystemDidWakeUpAsync() => SendAsync(new JsonObject { ["event"] = "systemDidWakeUp" });

        private Task SendForInstanceAsync(string context, Func<Instance, JsonObject> build)
        {
            JsonObject message;
            lock (_gate)
            {
                if (!_instances.TryGetValue(context, out var instance)) return Task.CompletedTask;
                message = build(instance);
            }
            return SendAsync(message);
        }

        private JsonObject InspectorEnvelope(string name, Instance instance) => new()
        {
            ["event"] = name,
            ["action"] = instance.Action.Uuid,
            ["context"] = instance.Context,
            ["device"] = _device.Id,
        };

        /// <summary>
        /// O titulo da tecla e a aparencia dele. O DroidDeck manda depois do willAppear e quando
        /// o rotulo do botao (o titulo escolhido pelo usuario) muda.
        /// </summary>
        public Task TitleParametersDidChangeAsync(string context, string? userTitle)
        {
            JsonObject message;
            lock (_gate)
            {
                var instance = Require(context);
                var look = instance.Action.State(instance.State);
                message = ActionMessage("titleParametersDidChange", instance);
                var payload = (JsonObject)message["payload"]!;
                payload.Remove("isInMultiAction");
                payload["title"] = !string.IsNullOrEmpty(userTitle)
                    ? userTitle
                    : instance.Titles[instance.State] ?? look.Title ?? "";
                payload["titleParameters"] = new JsonObject
                {
                    ["fontFamily"] = "",
                    ["fontSize"] = look.FontSize ?? 12,
                    ["fontStyle"] = "",
                    ["fontUnderline"] = false,
                    ["showTitle"] = look.ShowTitle,
                    ["titleAlignment"] = look.TitleAlignment ?? "bottom",
                    ["titleColor"] = look.TitleColor ?? "#ffffff",
                };
            }
            return SendAsync(message);
        }

        private Instance Require(string context) => _instances.TryGetValue(context, out var instance)
            ? instance : throw new ArgumentException("unknown context", nameof(context));

        private JsonObject ActionMessage(string name, Instance instance)
        {
            var payload = new JsonObject { ["settings"] = Clone(instance.Settings) };
            if (!instance.InMultiAction)
                payload["coordinates"] = new JsonObject { ["column"] = instance.Column, ["row"] = instance.Row };
            payload["controller"] = instance.Dial != null ? "Encoder" : "Keypad";
            payload["isInMultiAction"] = instance.InMultiAction;
            payload["resources"] = Clone(instance.Resources);
            payload["state"] = instance.State;
            return new JsonObject
            {
                ["event"] = name,
                ["action"] = instance.Action.Uuid,
                ["context"] = instance.Context,
                ["device"] = _device.Id,
                ["payload"] = payload,
            };
        }

        private async Task SendAsync(JsonObject message)
        {
            var server = _server ?? throw new InvalidOperationException("the host is not running");
            var json = message.ToJsonString();
            Raise(() => MessageTraced?.Invoke(false, json));
            if (!await server.SendAsync(json).ConfigureAwait(false))
                Log($"could not send {message["event"]}: the plugin is not connected");
        }

        // Balde de fichas: so o loop de leitura da conexao passa por aqui. Uma mensagem grande
        // vale por varias (uma ficha a cada 16 mil caracteres).
        private async Task ThrottleAsync(int length)
        {
            var now = Environment.TickCount64;
            _tokens = Math.Min(_options.MessageBurst, _tokens + (now - _refilled) / 1000.0 * _options.MessagesPerSecond);
            _refilled = now;
            if (_tokens < 1)
                await Task.Delay(TimeSpan.FromSeconds((1 - _tokens) / _options.MessagesPerSecond)).ConfigureAwait(false);
            _tokens -= 1 + length / (16 * 1024);
        }

        private async Task HandleMessageAsync(string json)
        {
            await ThrottleAsync(json.Length).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
            Raise(() => MessageTraced?.Invoke(true, json));
            try
            {
                if (JsonNode.Parse(json) is not JsonObject message || Text(message, "event") is not { } name)
                {
                    Log("ignored a message without an event");
                    return;
                }
                Materialize(message);
                await HandleCommandAsync(name, message).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // O conteudo vem do plugin: nada que ele mande pode derrubar o host. ArgumentException,
                // por exemplo, e o que o JsonNode lanca para chaves repetidas.
                Log("ignored a malformed message: " + e.Message);
            }
        }

        // O JsonNode monta os objetos so quando sao lidos: uma chave repetida em setSettings passaria
        // por aqui e so estouraria depois, no proximo keyDown. A profundidade ja e limitada pelo Parse.
        internal static void Materialize(JsonNode? node)
        {
            if (node is JsonObject obj)
                foreach (var property in obj) Materialize(property.Value);
            else if (node is JsonArray array)
                foreach (var item in array) Materialize(item);
        }

        private async Task HandleCommandAsync(string name, JsonObject message)
        {
            var context = Text(message, "context");
            var payload = message["payload"] as JsonObject;

            switch (name)
            {
                case "logMessage":
                    if (Text(payload, "message") is { } line) Log("plugin: " + line);
                    return;

                case "openUrl":
                    if (Text(payload, "url") is { } url)
                        Raise(() => OpenUrlRequested?.Invoke(url));
                    return;

                case "switchToProfile":
                    // O contexto e o segredo do plugin (como o SDK manda) e o aparelho, o nosso.
                    string device;
                    lock (_gate) device = _device.Id;
                    if (context != _pluginUuid || Text(message, "device") != device) break;
                    var profile = Text(payload, "profile");
                    if (profile == null && payload?["profile"] != null) break;
                    var page = payload == null ? null : Number(payload, "page");
                    if (page == null && payload?["page"] != null) break;
                    var wanted = string.IsNullOrEmpty(profile) ? null : profile;
                    Raise(() => ProfileSwitchRequested?.Invoke(wanted, page));
                    return;

                case "getGlobalSettings":
                case "setGlobalSettings":
                    // O contexto das configuracoes globais e o segredo do proprio plugin.
                    if (context != _pluginUuid) break;
                    if (name == "setGlobalSettings")
                    {
                        if (payload == null || !Fits(payload, _options.MaxGlobalSettingsBytes)) break;
                        var stored = Clone(payload);
                        lock (_gate) _globalSettings = stored;
                        Raise(() => GlobalSettingsChanged?.Invoke(Clone(stored)));
                    }
                    else
                    {
                        JsonObject reply;
                        lock (_gate)
                        {
                            reply = new JsonObject
                            {
                                ["event"] = "didReceiveGlobalSettings",
                                ["payload"] = new JsonObject { ["settings"] = Clone(_globalSettings) },
                            };
                        }
                        EchoId(message, reply);
                        await SendAsync(reply).ConfigureAwait(false);
                    }
                    return;

                case "getSettings":
                case "getResources":
                    JsonObject? answer = null;
                    lock (_gate)
                    {
                        if (context != null && (_instances.TryGetValue(context, out var found)
                                                || _retired.TryGetValue(context, out found)))
                            answer = ActionMessage(name == "getSettings" ? "didReceiveSettings" : "didReceiveResources", found);
                    }
                    if (answer == null) break;
                    // Com o id de volta, o SDK sabe que e resposta a um pedido e nao dispara
                    // onDidReceiveSettings.
                    EchoId(message, answer);
                    await SendAsync(answer).ConfigureAwait(false);
                    return;

                case "sendToPropertyInspector":
                    string? actionUuid = null;
                    var content = message["payload"];
                    lock (_gate)
                    {
                        if (context != null && _instances.TryGetValue(context, out var shown))
                            actionUuid = shown.Action.Uuid;
                    }
                    if (actionUuid == null || !message.ContainsKey("payload")
                        || !Fits(content, _options.MaxInspectorPayloadBytes)) break;
                    var inspectorCopy = content?.DeepClone();
                    Raise(() => InspectorMessage?.Invoke(context!, actionUuid, inspectorCopy));
                    return;

                case "setSettings":
                    JsonObject saved;
                    PluginActionSnapshot? updated = null;
                    lock (_gate)
                    {
                        if (context == null || payload == null || !Fits(payload, _options.MaxSettingsBytes)) break;
                        var live = _instances.TryGetValue(context, out var target);
                        if (!live && !_retired.TryGetValue(context, out target)) break;
                        target!.Settings = Clone(payload);
                        saved = Clone(payload);
                        if (live) updated = target.Snapshot();
                    }
                    Raise(() => SettingsChanged?.Invoke(context, saved));
                    if (updated != null) Raise(() => InstanceChanged?.Invoke(updated));
                    return;

                case "setResources":
                    if (context == null || PluginResources.Read(payload) is not { } resources) break;
                    lock (_gate)
                    {
                        if (!_instances.TryGetValue(context, out var owner) && !_retired.TryGetValue(context, out owner))
                            break;
                        owner.Resources = Clone(resources);
                    }
                    Raise(() => ResourcesChanged?.Invoke(context, resources));
                    return;

                case "setTitle":
                case "setImage":
                case "setState":
                    PluginActionSnapshot changed;
                    lock (_gate)
                    {
                        if (context == null || !_instances.TryGetValue(context, out var instance) || payload == null
                            || !Apply(name, instance, payload))
                            break;
                        changed = instance.Snapshot();
                    }
                    Raise(() => InstanceChanged?.Invoke(changed));
                    return;

                case "setFeedback":
                case "setFeedbackLayout":
                case "setTriggerDescription":
                    if (payload == null || context == null) break;
                    if (name == "setFeedback" && !Fits(payload, _options.MaxFeedbackBytes)) break;
                    // O arquivo do layout e lido fora do _gate.
                    PluginLayout? next = null;
                    if (name == "setFeedbackLayout"
                        && (Text(payload, "layout") is not { } wantedLayout || (next = LoadLayout(wantedLayout)) == null))
                        break;
                    PluginActionSnapshot screen;
                    lock (_gate)
                    {
                        // So dials: numa tecla o comando nao quer dizer nada.
                        if (!_instances.TryGetValue(context, out var knob) || knob.Dial == null) break;
                        if (name == "setFeedback")
                        {
                            if (!ApplyFeedback(knob, payload)) return;
                        }
                        else if (name == "setFeedbackLayout")
                        {
                            // Um layout novo comeca com os valores dele.
                            if (ReferenceEquals(knob.Dial.Layout, next)) return;
                            knob.Dial = PluginDialState.Of(next!, knob.Dial.Triggers);
                        }
                        else
                        {
                            // Vazio = voltar ao manifest; o que nao vier fica sem descricao.
                            var triggers = payload.Count == 0
                                ? knob.Action.Encoder.Triggers
                                : PluginDialTriggers.Of(Text(payload, "rotate"), Text(payload, "push"),
                                    Text(payload, "touch"), Text(payload, "longTouch"));
                            if (triggers == knob.Dial.Triggers) return;
                            knob.Dial = knob.Dial with { Triggers = triggers };
                        }
                        screen = knob.Snapshot();
                    }
                    Raise(() => InstanceChanged?.Invoke(screen));
                    return;

                case "showOk":
                case "showAlert":
                    lock (_gate)
                    {
                        if (context == null || !_instances.ContainsKey(context)) break;
                    }
                    var feedback = name == "showOk" ? PluginFeedback.Ok : PluginFeedback.Alert;
                    Raise(() => Feedback?.Invoke(context!, feedback));
                    return;

                default:
                    // O que o DroidDeck nao tem (a barra do Neo...): ignorado, sem resposta.
                    LogUnsupported(name);
                    return;
            }

            Log("ignored " + name + ": unknown context or invalid payload");
        }

        // Dentro de _gate. True se algo mudou. Uma chave que o layout nao tem e ignorada, menos
        // "title", que e o setTitle do SDK num dial.
        private bool ApplyFeedback(Instance instance, JsonObject payload)
        {
            var dial = instance.Dial!;
            var items = new Dictionary<string, PluginItemProps>(dial.Items);
            var changed = false;
            foreach (var (key, value) in payload.Take(MaxFeedbackKeys))
            {
                var item = dial.Layout.Item(key);
                if (key == "title")
                {
                    var text = PluginLayout.TextValue(value is JsonObject o ? o["value"] : value);
                    if (text != null && instance.Titles.Any(t => t != text))
                    {
                        Array.Fill(instance.Titles, text);
                        changed = true;
                    }
                    // A aparencia do titulo e escolha do usuario: so o resto do objeto vale.
                    if (item == null || value is not JsonObject titled) continue;
                    var look = PluginLayout.Read(item.Type, titled, _ => null) with
                    {
                        Value = null, Color = null, Alignment = null, FontSize = null, FontWeight = null,
                    };
                    changed |= Keep(items, item, look);
                    continue;
                }
                if (item == null) continue;

                // Um texto ou um numero soltos sao o "value" do item.
                var source = value as JsonObject ?? new JsonObject { ["value"] = value?.DeepClone() };
                var props = PluginLayout.Read(item.Type, source, raw =>
                    raw.Length > _options.MaxImageChars ? null : PluginLayout.PluginImageValue(raw, _manifest.Folder));
                if (item.Type == "pixmap" && props.Value is { } image)
                {
                    var others = items.Where(p => p.Key != key && dial.Layout.Item(p.Key)?.Type == "pixmap")
                        .Sum(p => p.Value.Value?.Length ?? 0);
                    if (others + image.Length > _options.MaxDialImageChars) props = props with { Value = null };
                }
                changed |= Keep(items, item, props);
            }
            if (changed) instance.Dial = dial with { Items = items };
            return changed;
        }

        private static bool Keep(Dictionary<string, PluginItemProps> items, PluginLayoutItem item, PluginItemProps props)
        {
            var before = items.GetValueOrDefault(item.Key) ?? new PluginItemProps();
            var after = before.Merge(props);
            if (after == before) return false;
            items[item.Key] = after;
            return true;
        }

        // Cada nome uma vez so: um plugin que repete o pedido nao enche o log.
        private void LogUnsupported(string name)
        {
            lock (_unsupported)
            {
                if (_unsupported.Count >= MaxUnsupportedNames || !_unsupported.Add(name)) return;
            }
            Log("unsupported command: " + (name.Length > 80 ? name[..80] : name));
        }

        internal static bool Fits(JsonNode? payload, int maxBytes) =>
            System.Text.Encoding.UTF8.GetByteCount(payload?.ToJsonString() ?? "null") <= maxBytes;

        private bool Apply(string name, Instance instance, JsonObject payload)
        {
            if (name == "setState")
            {
                if (Number(payload, "state") is not { } next || next < 0 || next >= instance.Action.StateCount) return false;
                instance.State = next;
                return true;
            }

            // So o "software" (a janela do Stream Deck): a tecla nao muda.
            if (Number(payload, "target") == TargetSoftwareOnly) return false;

            // Campo ausente = voltar ao padrao; campo com outro tipo = mensagem invalida.
            var field = name == "setTitle" ? "title" : "image";
            var value = Text(payload, field);
            if (value == null && payload[field] != null) return false;
            if (name == "setTitle" && value?.Length > MaxTitleChars) value = value[..MaxTitleChars];
            if (name == "setImage" && value?.Length > _options.MaxImageChars) return false;

            if (name == "setImage" && !string.IsNullOrEmpty(value))
            {
                value = NormalizeImage(value);
                if (value == null) return false;
            }
            else if (name == "setImage")
            {
                value = null;
            }

            // Num dial a imagem e a do item "icon": vale o que chegou por ultimo.
            if (name == "setImage" && instance.Dial is { } shown
                && shown.Items.GetValueOrDefault("icon") is { Value: not null } icon)
                instance.Dial = shown with
                {
                    Items = new Dictionary<string, PluginItemProps>(shown.Items) { ["icon"] = icon with { Value = null } },
                };

            var values = name == "setTitle" ? instance.Titles : instance.Images;
            if (payload["state"] == null)
                Array.Fill(values, value);
            else if (Number(payload, "state") is { } state && state >= 0 && state < values.Length)
                values[state] = value;
            else
                return false;
            return true;
        }

        private string? NormalizeImage(string image)
        {
            if (image.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return image;
            if (image.TrimStart().StartsWith('<')) return image;
            return image.Length > 1024 ? null : PluginManifest.ResolveInside(_manifest.Folder, image);
        }

        private static void EchoId(JsonObject request, JsonObject reply)
        {
            if (Text(request, "id") is { } id) reply["id"] = id;
        }

        private static string? Text(JsonObject? obj, string name) =>
            obj?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        private static int? Number(JsonObject obj, string name) =>
            obj[name] is JsonValue value && value.TryGetValue(out int number) ? number : null;

        private static JsonObject Clone(JsonObject source) => (JsonObject)source.DeepClone();

        private JsonObject DeviceInfo() => DeviceInfo(_device);

        private static JsonObject DeviceInfo(PluginDevice source) => new()
        {
            ["name"] = source.Name,
            ["size"] = new JsonObject { ["columns"] = source.Columns, ["rows"] = source.Rows },
            ["type"] = source.Type,
        };

        /// <summary>
        /// O "info" do registro, igual para o processo e para o Property Inspector. Nada aqui
        /// pode ser segredo do DroidDeck: a pagina do plugin le tudo.
        /// </summary>
        internal static string RegistrationInfo(PluginManifest manifest, PluginHostOptions options)
        {
            var device = DeviceInfo(options.Device);
            device["id"] = options.Device.Id;
            return new JsonObject
            {
                ["application"] = new JsonObject
                {
                    ["font"] = "Segoe UI",
                    ["language"] = options.Language,
                    ["platform"] = "windows",
                    ["platformVersion"] = Environment.OSVersion.Version.ToString(),
                    ["version"] = options.ApplicationVersion,
                },
                ["colors"] = new JsonObject
                {
                    ["buttonMouseOverBackgroundColor"] = "#464646FF",
                    ["buttonPressedBackgroundColor"] = "#303030FF",
                    ["buttonPressedBorderColor"] = "#646464FF",
                    ["buttonPressedTextColor"] = "#969696FF",
                    ["highlightColor"] = "#0078FFFF",
                },
                ["devicePixelRatio"] = 1,
                ["devices"] = new JsonArray(device),
                ["plugin"] = new JsonObject { ["uuid"] = manifest.Uuid, ["version"] = manifest.Version },
            }.ToJsonString();
        }

        private void Log(string text)
        {
            if (text.Length > MaxLogEntryChars) text = text[..MaxLogEntryChars] + "...";
            lock (_log)
            {
                _log.Enqueue(text);
                while (_log.Count > MaxLogEntries) _log.Dequeue();
            }
            try { Logged?.Invoke(text); }
            catch (Exception) { /* um assinante com defeito nao derruba o host */ }
        }

        private void Raise(Action raise)
        {
            try { raise(); }
            catch (Exception e) { Log("an event handler failed: " + e.Message); }
        }

        public async ValueTask DisposeAsync()
        {
            // Primeiro o processo: assim ele nao fica tentando reconectar.
            Interlocked.Exchange(ref _process, null)?.Dispose();
            if (Interlocked.Exchange(ref _server, null) is { } server)
                await server.DisposeAsync().ConfigureAwait(false);
        }
    }
}
