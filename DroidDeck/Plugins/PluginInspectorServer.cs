using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using DroidDeck.Lib;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DroidDeck.Plugins
{
    /// <summary>Limites do Property Inspector. Os testes usam valores pequenos.</summary>
    internal sealed record PluginInspectorLimits
    {
        public int MaxSessions { get; init; } = 8;
        /// <summary>Sessao criada em que ninguem se registrou e descartada.</summary>
        public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);
        /// <summary>Quanto uma conexao pode ficar sem mandar o registro.</summary>
        public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);
        public int MaxSettingsBytes { get; init; } = 64 * 1024;
        public int MaxGlobalSettingsBytes { get; init; } = 256 * 1024;
        public int MaxPayloadBytes { get; init; } = 256 * 1024;
        /// <summary>Uma mensagem maior que isso fecha a conexao (e a sessao).</summary>
        public int MaxMessageBytes { get; init; } = 320 * 1024;
        public int MessagesPerSecond { get; init; } = 50;
        public int MessageBurst { get; init; } = 200;
        public int LogsPerMinute { get; init; } = 60;
        public long MaxFileBytes { get; init; } = 20L * 1024 * 1024;
    }

    /// <summary>As configuracoes e o lugar de uma instancia, como a pagina as ve.</summary>
    internal sealed record PluginInspectorInstance(int Column, int Row, int State, JsonObject Settings,
        bool InMultiAction = false)
    {
        public JsonObject Resources { get; init; } = new();
        public bool Dial { get; init; }
    }

    /// <summary>
    /// O que uma sessao do Property Inspector alcanca: a fila de UM plugin. Quem implementa e o
    /// <see cref="PluginRunner"/>. O servidor sempre passa o contexto da propria sessao, nunca
    /// o que a pagina mandou.
    /// </summary>
    internal interface IPluginInspectorTarget
    {
        PluginInspectorInstance? ReadInstance(string context);
        JsonObject ReadGlobalSettings();
        void InspectorOpened(string context, string sessionId);
        void InspectorClosed(string context, string sessionId);
        void InspectorSetSettings(string context, JsonObject settings);
        void InspectorSetResources(string context, JsonObject resources);
        void InspectorSetGlobalSettings(JsonObject settings);
        void InspectorSendToPlugin(string context, JsonNode? payload);
        void InspectorOpenUrl(string url);
        void InspectorLog(string text);
    }

    /// <summary>Para quem uma sessao vale: um plugin e um botao salvo.</summary>
    internal sealed record PluginInspectorSpec(
        string PluginId, string Context, string ActionUuid, string Folder, string[] Entry,
        IPluginInspectorTarget Target, string DeviceId,
        /// <summary>O "info" da funcao de conexao (sem nenhum segredo do DroidDeck).</summary>
        string Info,
        int ConfiguratorPort);

    internal sealed class PluginInspectorSession
    {
        /// <summary>Nome da sessao no configurador (para fechar). Nao e o segredo.</summary>
        public string Id { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        /// <summary>256 bits: vai no caminho dos arquivos e e o "uuid" do registro.</summary>
        public string Secret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        public required PluginInspectorSpec Spec { get; init; }

        // Protegidos pelo lock do servidor.
        public bool Claimed;
        public bool Registered;
        public bool Closed;

        public CancellationTokenSource Lifetime { get; } = new();
        public Channel<string> Outbound { get; } = Channel.CreateBounded<string>(
            new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public System.Threading.Timer? Expiry;

        // So o loop de leitura da conexao mexe nestes.
        public double Tokens;
        public long Refilled = Environment.TickCount64;
        public long LogWindow = Environment.TickCount64;
        public int Logs;
    }

    /// <summary>
    /// Property Inspector: a tela de configuracao que o plugin traz em HTML. E codigo de
    /// terceiros rodando no navegador de quem usa o PC, entao fica num servidor separado:
    /// so 127.0.0.1, numa porta propria (nunca a do DroidDeck), e nada dele sai da origem do
    /// configurador (que consegue a chave de API sem senha).
    ///
    /// Cada sessao e criada pelo configurador no PC para UM botao salvo. O segredo dela e o
    /// que da acesso aos arquivos do plugin e ao WebSocket; a sessao so enxerga as
    /// configuracoes desse botao e as globais desse plugin. A pagina fica num iframe e numa
    /// CSP "sandbox" sem allow-same-origin (origem opaca). Para paginas feitas para o aplicativo
    /// do Stream Deck nao quebrarem no sandbox, ver <see cref="PluginInspectorShim"/>.
    /// </summary>
    internal sealed class PluginInspectorServer : IAsyncDisposable
    {
        public const string RegisterEvent = "registerPropertyInspector";
        private const string NullOrigin = "null";
        private const int MaxRegistrationBytes = 4 * 1024;
        private const int MaxPendingConnections = 8;
        private const int MaxLogChars = 500;
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

        private readonly PluginInspectorLimits _limits;
        private readonly ILogger _logger;
        private readonly object _lock = new();
        private readonly SemaphoreSlim _startStop = new(1, 1);
        private readonly Dictionary<string, PluginInspectorSession> _sessions = new(StringComparer.Ordinal);
        private WebApplication? _app;
        private int _port;
        private int _pending;

        public PluginInspectorServer(PluginInspectorLimits limits, ILogger logger)
        {
            _limits = limits;
            _logger = logger;
        }

        /// <summary>0 enquanto o servidor nao esta de pe.</summary>
        public int Port => Volatile.Read(ref _port);

        public int Count
        {
            get { lock (_lock) return _sessions.Count; }
        }

        // ---- Ciclo de vida ----

        public async Task EnsureStartedAsync()
        {
            await _startStop.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_app != null) return;
                var app = await ListenAsync().ConfigureAwait(false);
                // A porta do DroidDeck tem o adb reverse para o celular: nunca ela.
                if (PortOf(app) == PairingInfo.Port)
                {
                    var other = await ListenAsync().ConfigureAwait(false);
                    await StopAppAsync(app).ConfigureAwait(false);
                    app = other;
                }
                _app = app;
                Volatile.Write(ref _port, PortOf(app));
            }
            finally { _startStop.Release(); }
        }

        private async Task<WebApplication> ListenAsync()
        {
            // Builder vazio: nao le appsettings nem variaveis de ambiente, entao nada de fora
            // acrescenta um endpoint que nao seja o de loopback abaixo.
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxConcurrentConnections = 64;
                options.Limits.MaxConcurrentUpgradedConnections = 32;
                options.Limits.MaxRequestBodySize = 0;
                options.Listen(IPAddress.Loopback, 0);
            });
            var app = builder.Build();
            app.UseWebSockets();
            app.Run(HandleAsync);
            await app.StartAsync().ConfigureAwait(false);
            return app;
        }

        private static int PortOf(WebApplication app) => new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;

        private static async Task StopAppAsync(WebApplication app)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await app.StopAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            await app.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>Fecha todas as sessoes e a porta.</summary>
        public async Task StopAsync()
        {
            await _startStop.WaitAsync().ConfigureAwait(false);
            try
            {
                CloseWhere(_ => true);
                var app = _app;
                _app = null;
                Volatile.Write(ref _port, 0);
                if (app != null) await StopAppAsync(app).ConfigureAwait(false);
            }
            finally { _startStop.Release(); }
        }

        public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

        // ---- Sessoes ----

        /// <summary>
        /// Cria uma sessao (o servidor precisa estar de pe). Abrir de novo a tela do mesmo
        /// botao fecha a anterior. Null = ha sessoes demais abertas.
        /// </summary>
        public PluginInspectorSession? Create(PluginInspectorSpec spec)
        {
            lock (_lock)
            {
                if (_app == null) throw new InvalidOperationException("the inspector server is not running");
                foreach (var old in _sessions.Values.Where(s => s.Spec.PluginId == spec.PluginId
                             && s.Spec.Context == spec.Context).ToList())
                    CloseLocked(old);
                if (_sessions.Count >= _limits.MaxSessions) return null;
                var session = new PluginInspectorSession { Spec = spec, Tokens = _limits.MessageBurst };
                _sessions[session.Secret] = session;
                session.Expiry = new System.Threading.Timer(_ =>
                {
                    lock (_lock)
                        if (!session.Registered) CloseLocked(session);
                }, null, _limits.ConnectTimeout, Timeout.InfiniteTimeSpan);
                return session;
            }
        }

        public string Url(PluginInspectorSession session) =>
            $"http://127.0.0.1:{Port}{PluginInspectorFiles.Prefix}{session.Secret}/"
            + string.Join('/', session.Spec.Entry.Select(Uri.EscapeDataString));

        public PluginInspectorSession? FindById(string id)
        {
            lock (_lock) return _sessions.Values.FirstOrDefault(s => s.Id == id);
        }

        public bool Close(string id)
        {
            lock (_lock)
            {
                var session = _sessions.Values.FirstOrDefault(s => s.Id == id);
                if (session == null) return false;
                CloseLocked(session);
                return true;
            }
        }

        public void CloseWhere(Func<PluginInspectorSession, bool> which)
        {
            lock (_lock)
                foreach (var session in _sessions.Values.Where(which).ToList())
                    CloseLocked(session);
        }

        public void ClosePlugin(string pluginId) => CloseWhere(s => SamePlugin(s, pluginId));

        private static bool SamePlugin(PluginInspectorSession session, string pluginId) =>
            session.Spec.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase);

        // O aviso ao alvo sai de dentro do lock: assim um "fechou" nunca passa na frente do
        // "abriu". O alvo nunca chama o servidor segurando o lock dele.
        private void CloseLocked(PluginInspectorSession session)
        {
            if (session.Closed) return;
            session.Closed = true;
            _sessions.Remove(session.Secret);
            session.Expiry?.Dispose();
            session.Outbound.Writer.TryComplete();
            // No pool: os callbacks do cancelamento nao podem rodar segurando este lock.
            _ = session.Lifetime.CancelAsync();
            if (session.Registered) session.Spec.Target.InspectorClosed(session.Spec.Context, session.Id);
        }

        // ---- Do plugin para a pagina ----

        /// <summary>sendToPropertyInspector: so a tela aberta daquela instancia exata.</summary>
        public void FromPlugin(string pluginId, string context, string actionUuid, JsonNode? payload)
        {
            foreach (var session in Open(pluginId, context))
                Send(session, new JsonObject
                {
                    ["action"] = actionUuid,
                    ["context"] = context,
                    ["event"] = "sendToPropertyInspector",
                    ["payload"] = payload?.DeepClone(),
                });
        }

        /// <summary>O plugin mudou as configuracoes da instancia.</summary>
        public void SettingsChanged(string pluginId, string context)
        {
            foreach (var session in Open(pluginId, context))
                if (SettingsMessage(session, "didReceiveSettings") is { } message)
                    Send(session, message);
        }

        /// <summary>O plugin mudou os recursos de uma instancia.</summary>
        public void ResourcesChanged(string pluginId, string context)
        {
            foreach (var session in Open(pluginId, context))
                if (SettingsMessage(session, "didReceiveResources") is { } message)
                    Send(session, message);
        }

        /// <param name="except">A pagina que fez a mudanca nao recebe de volta.</param>
        public void GlobalSettingsChanged(string pluginId, PluginInspectorSession? except = null)
        {
            foreach (var session in Open(pluginId, null))
                if (session != except)
                    Send(session, GlobalMessage(session));
        }

        private List<PluginInspectorSession> Open(string pluginId, string? context)
        {
            lock (_lock)
                return _sessions.Values.Where(s => s.Registered && SamePlugin(s, pluginId)
                    && (context == null || s.Spec.Context == context)).ToList();
        }

        private static JsonObject GlobalMessage(PluginInspectorSession session) => new()
        {
            ["event"] = "didReceiveGlobalSettings",
            ["payload"] = new JsonObject { ["settings"] = session.Spec.Target.ReadGlobalSettings() },
        };

        private static JsonObject? SettingsMessage(PluginInspectorSession session, string name) =>
            session.Spec.Target.ReadInstance(session.Spec.Context) is not { } instance ? null : new JsonObject
            {
                ["action"] = session.Spec.ActionUuid,
                ["context"] = session.Spec.Context,
                ["device"] = session.Spec.DeviceId,
                ["event"] = name,
                ["payload"] = InstancePayload(instance),
            };

        private static JsonObject InstancePayload(PluginInspectorInstance instance)
        {
            var payload = new JsonObject { ["settings"] = instance.Settings.DeepClone() };
            // Um passo de multi-acao nao ocupa uma casa do deck.
            if (!instance.InMultiAction)
                payload["coordinates"] = new JsonObject { ["column"] = instance.Column, ["row"] = instance.Row };
            payload["controller"] = instance.Dial ? "Encoder" : "Keypad";
            payload["isInMultiAction"] = instance.InMultiAction;
            payload["resources"] = instance.Resources.DeepClone();
            payload["state"] = instance.State;
            return payload;
        }

        // Uma pagina que parou de ler perde mensagens; ela nunca segura o plugin.
        private void Send(PluginInspectorSession session, JsonObject message)
        {
            var json = message.ToJsonString();
            if (json.Length > 2 * _limits.MaxPayloadBytes || !session.Outbound.Writer.TryWrite(json))
                _logger.LogDebug("Property Inspector message dropped for {Plugin}", session.Spec.PluginId);
        }

        // ---- HTTP ----

        private async Task HandleAsync(HttpContext context)
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.CacheControl = "no-store";
            headers["Content-Security-Policy"] = PluginInspectorFiles.DeniedPolicy;
            try
            {
                if (!IsAllowedCaller(context))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                if (context.WebSockets.IsWebSocketRequest) await HandleSocketAsync(context).ConfigureAwait(false);
                else await HandleFileAsync(context).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException
                                          or WebSocketException or ObjectDisposedException)
            {
                _logger.LogDebug("Property Inspector request ended: {Message}", e.Message);
                if (!context.Response.HasStarted) context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }

        // O Host precisa ser exatamente o nosso endereco: barra DNS rebinding (um dominio de
        // fora apontando para 127.0.0.1). Um celular pelo USB tambem chega como loopback.
        private bool IsAllowedCaller(HttpContext context)
        {
            var remote = context.Connection.RemoteIpAddress;
            return remote != null && IPAddress.IsLoopback(remote)
                && context.Request.Host.Value == $"127.0.0.1:{Port}"
                && !UsbBridge.IsForwarded(remote, context.Connection.RemotePort, Port);
        }

        private async Task HandleFileAsync(HttpContext context)
        {
            var response = context.Response;
            response.StatusCode = StatusCodes.Status404NotFound;
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)) return;

            var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (PluginInspectorFiles.ParseTarget(raw) is not var (secret, segments)) return;
            if (Find(secret) is not { } session) return;

            byte[] body;
            string type;
            if (string.Join('/', segments) == PluginInspectorFiles.BootstrapPath)
            {
                if (Bootstrap(session) is not { } script) return;
                body = Encoding.UTF8.GetBytes(script);
                type = "text/javascript; charset=utf-8";
            }
            else if (string.Join('/', segments) == PluginInspectorFiles.ShimPath)
            {
                body = Encoding.UTF8.GetBytes(PluginInspectorShim.Script);
                type = "text/javascript; charset=utf-8";
            }
            else if (string.Join('/', segments) == PluginInspectorLibraries.SdpiPath)
            {
                body = PluginInspectorLibraries.Sdpi;
                type = "text/javascript; charset=utf-8";
            }
            else if (segments.Length == 1 && PluginInspectorFiles.IsLocaleName(segments[0]))
            {
                if (PluginInspectorFiles.Locale(session.Spec.Folder, segments[0]) is not { } strings) return;
                body = strings;
                type = "application/json; charset=utf-8";
            }
            else
            {
                if (PluginInspectorFiles.Resolve(session.Spec.Folder, segments) is not { } file) return;
                if (new FileInfo(file).Length > _limits.MaxFileBytes) return;
                type = PluginInspectorFiles.ContentType(file)!;
                body = string.Join('/', segments).Equals(string.Join('/', session.Spec.Entry),
                        StringComparison.OrdinalIgnoreCase)
                    ? await EntryPageAsync(file, session).ConfigureAwait(false)
                    : await File.ReadAllBytesAsync(file, context.RequestAborted).ConfigureAwait(false);
            }

            response.StatusCode = StatusCodes.Status200OK;
            response.Headers["Content-Security-Policy"] =
                PluginInspectorFiles.ContentSecurityPolicy(Port, session.Secret, session.Spec.ConfiguratorPort);
            // Com origem opaca, fonte e <script type="module"> so carregam com CORS para "null".
            // So quem ja sabe o segredo do caminho chega ate aqui.
            response.Headers.AccessControlAllowOrigin = NullOrigin;
            response.ContentType = type;
            response.ContentLength = body.Length;
            if (HttpMethods.IsGet(context.Request.Method))
                await response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        }

        // Dois scripts do DroidDeck, sem precisar entender o HTML do plugin: o de compatibilidade
        // antes de tudo, e o da conexao no fim do arquivo (o navegador o coloca dentro do body).
        // Bibliotecas conhecidas que a pagina buscaria na internet viram a copia do DroidDeck.
        private static async Task<byte[]> EntryPageAsync(string file, PluginInspectorSession session)
        {
            var html = await File.ReadAllTextAsync(file).ConfigureAwait(false);
            string Own(string path) => PluginInspectorFiles.Prefix + session.Secret + "/" + path;
            string Tag(string path) => "<script src=\"" + Own(path) + "\"></script>";
            html = PluginInspectorLibraries.UseLocalCopies(html, Own(PluginInspectorLibraries.SdpiPath));
            return Encoding.UTF8.GetBytes(
                PluginInspectorShim.InsertFirst(html, Tag(PluginInspectorFiles.ShimPath))
                + "\n" + Tag(PluginInspectorFiles.BootstrapPath) + "\n");
        }

        /// <summary>
        /// Chama connectElgatoStreamDeckSocket depois que os scripts da pagina carregaram. Os
        /// valores vao como literais de texto gerados pelo serializador (que escapa &lt;, &gt;,
        /// aspas e separadores de linha).
        /// </summary>
        private string? Bootstrap(PluginInspectorSession session)
        {
            if (session.Spec.Target.ReadInstance(session.Spec.Context) is not { } instance) return null;
            var actionInfo = new JsonObject
            {
                ["action"] = session.Spec.ActionUuid,
                ["context"] = session.Spec.Context,
                ["device"] = session.Spec.DeviceId,
                ["payload"] = InstancePayload(instance),
            }.ToJsonString();
            var arguments = JsonSerializer.Serialize(new[]
            {
                Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                session.Secret, RegisterEvent, session.Spec.Info, actionInfo,
            });
            return """
                (function () {
                  "use strict";
                  var args = @ARGS;
                  var tries = 0;
                  function connect() {
                    if (typeof window.connectElgatoStreamDeckSocket === "function") {
                      window.connectElgatoStreamDeckSocket.apply(window, args);
                    } else if (++tries < 50) {
                      setTimeout(connect, 100);
                    }
                  }
                  if (document.readyState === "complete") setTimeout(connect, 0);
                  else window.addEventListener("load", function () { setTimeout(connect, 0); });
                })();
                """.Replace("@ARGS", arguments);
        }

        // Compara com todas, em tempo constante.
        private PluginInspectorSession? Find(string secret)
        {
            var bytes = Encoding.UTF8.GetBytes(secret);
            PluginInspectorSession? found = null;
            lock (_lock)
                foreach (var session in _sessions.Values)
                    if (CryptographicOperations.FixedTimeEquals(bytes, Encoding.UTF8.GetBytes(session.Secret)))
                        found = session;
            return found;
        }

        // ---- WebSocket ----

        private async Task HandleSocketAsync(HttpContext context)
        {
            // A pagina em sandbox manda "Origin: null". Uma origem de verdade e um site.
            if (context.Request.Path != "/" || context.Request.Headers.Origin != NullOrigin || Count == 0)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (Interlocked.Increment(ref _pending) > MaxPendingConnections)
            {
                Interlocked.Decrement(ref _pending);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            var pending = true;
            PluginInspectorSession? session = null;
            try
            {
                using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
                string? first;
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted))
                {
                    handshake.CancelAfter(_limits.HandshakeTimeout);
                    first = await PluginSocketServer.ReceiveAsync(socket, MaxRegistrationBytes, Debug, handshake.Token)
                        .ConfigureAwait(false);
                }
                if (first == null) return;

                session = Register(first);
                if (session == null)
                {
                    _logger.LogWarning("Property Inspector connection rejected: invalid or reused registration");
                    await PluginSocketServer.CloseAsync(socket, WebSocketCloseStatus.PolicyViolation,
                        "registration rejected").ConfigureAwait(false);
                    return;
                }
                Interlocked.Decrement(ref _pending);
                pending = false;

                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
                    session.Lifetime.Token, context.RequestAborted);
                var writer = WriteAsync(socket, session, lifetime.Token);
                try
                {
                    while (await PluginSocketServer.ReceiveAsync(socket, _limits.MaxMessageBytes, Debug, lifetime.Token)
                               .ConfigureAwait(false) is { } message)
                    {
                        await ThrottleAsync(session, message.Length, lifetime.Token).ConfigureAwait(false);
                        lifetime.Token.ThrowIfCancellationRequested();
                        Handle(session, message);
                    }
                }
                finally
                {
                    lifetime.Cancel();
                    await writer.ConfigureAwait(false);
                }
            }
            finally
            {
                if (pending) Interlocked.Decrement(ref _pending);
                // A conexao acabou: a sessao tambem (o segredo deixa de valer).
                if (session != null)
                    lock (_lock) CloseLocked(session);
            }
        }

        private void Debug(string text) => _logger.LogDebug("Property Inspector: {Message}", text);

        /// <summary>A sessao do registro, que ainda nao tem conexao. Null = recusado.</summary>
        private PluginInspectorSession? Register(string message)
        {
            string? secret = null;
            try
            {
                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String
                    && e.GetString() == RegisterEvent
                    && root.TryGetProperty("uuid", out var u) && u.ValueKind == JsonValueKind.String)
                    secret = u.GetString();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return null;
            }
            if (secret == null) return null;

            lock (_lock)
            {
                var session = Find(secret);
                if (session == null || session.Claimed || session.Closed) return null;
                session.Claimed = session.Registered = true;
                session.Expiry?.Dispose();
                session.Spec.Target.InspectorOpened(session.Spec.Context, session.Id);
                return session;
            }
        }

        private async Task WriteAsync(WebSocket socket, PluginInspectorSession session, CancellationToken cancellation)
        {
            try
            {
                await foreach (var message in session.Outbound.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    timeout.CancelAfter(SendTimeout);
                    await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true,
                        timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException
                                          or ObjectDisposedException or InvalidOperationException)
            {
                Debug("send ended: " + e.Message);
            }
        }

        // Como com os plugins: acima do limite a leitura espera. Uma mensagem grande vale por varias.
        private async Task ThrottleAsync(PluginInspectorSession session, int length, CancellationToken cancellation)
        {
            var now = Environment.TickCount64;
            session.Tokens = Math.Min(_limits.MessageBurst,
                session.Tokens + (now - session.Refilled) / 1000.0 * _limits.MessagesPerSecond);
            session.Refilled = now;
            if (session.Tokens < 1)
                await Task.Delay(TimeSpan.FromSeconds((1 - session.Tokens) / _limits.MessagesPerSecond), cancellation)
                    .ConfigureAwait(false);
            session.Tokens -= 1 + length / (16 * 1024);
        }

        /// <summary>
        /// Uma mensagem da pagina. "context" e "action" que ela mandar sao ignorados: tudo vale
        /// para a instancia e o plugin da sessao. So os comandos abaixo existem.
        /// </summary>
        private void Handle(PluginInspectorSession session, string json)
        {
            var target = session.Spec.Target;
            try
            {
                if (JsonNode.Parse(json) is not JsonObject message || Text(message, "event") is not { } name) return;
                // Chaves repetidas so estouram na leitura: forca agora.
                PluginHost.Materialize(message);
                lock (_lock)
                    if (session.Closed) return;
                var payload = message["payload"] as JsonObject;
                var id = Text(message, "id") is { Length: <= 100 } request ? request : null;

                switch (name)
                {
                    case "getSettings":
                        Reply(session, SettingsMessage(session, "didReceiveSettings"), id);
                        break;
                    case "getResources":
                        Reply(session, ResourcesMessage(session), id);
                        break;
                    case "setResources":
                        // So os textos sao guardados (ver PluginResources); nada e lido do disco.
                        if (PluginResources.Read(payload) is { } resources)
                            target.InspectorSetResources(session.Spec.Context, resources);
                        // Quem mandou id espera uma resposta, com o que esta guardado.
                        if (id != null) Reply(session, ResourcesMessage(session), id);
                        break;
                    case "setSettings":
                        if (payload != null && PluginHost.Fits(payload, _limits.MaxSettingsBytes))
                            target.InspectorSetSettings(session.Spec.Context, (JsonObject)payload.DeepClone());
                        break;
                    case "getGlobalSettings":
                        Reply(session, GlobalMessage(session), id);
                        break;
                    case "setGlobalSettings":
                        if (payload == null || !PluginHost.Fits(payload, _limits.MaxGlobalSettingsBytes)) break;
                        target.InspectorSetGlobalSettings((JsonObject)payload.DeepClone());
                        GlobalSettingsChanged(session.Spec.PluginId, except: session);
                        break;
                    case "sendToPlugin":
                        if (message.ContainsKey("payload") && PluginHost.Fits(message["payload"], _limits.MaxPayloadBytes))
                            target.InspectorSendToPlugin(session.Spec.Context, message["payload"]?.DeepClone());
                        break;
                    case "openUrl":
                        if (Text(payload, "url") is { } url) target.InspectorOpenUrl(url);
                        break;
                    case "logMessage":
                        if (Text(payload, "message") is { } line && AllowLog(session))
                            target.InspectorLog(line.Length > MaxLogChars ? line[..MaxLogChars] + "..." : line);
                        break;
                }
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                Debug("ignored a malformed message: " + e.Message);
            }
        }

        private static JsonObject? ResourcesMessage(PluginInspectorSession session) =>
            SettingsMessage(session, "didReceiveResources");

        private void Reply(PluginInspectorSession session, JsonObject? message, string? id)
        {
            if (message == null) return;
            if (id != null) message["id"] = id;
            Send(session, message);
        }

        private bool AllowLog(PluginInspectorSession session)
        {
            var now = Environment.TickCount64;
            if (now - session.LogWindow >= 60_000)
            {
                session.LogWindow = now;
                session.Logs = 0;
            }
            return session.Logs++ < _limits.LogsPerMinute;
        }

        private static string? Text(JsonObject? obj, string name) =>
            obj?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }
}
