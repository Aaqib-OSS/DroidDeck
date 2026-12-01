using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// WebSocket de um unico plugin: so em 127.0.0.1, porta escolhida pelo sistema, e uma unica
    /// conexao registrada, a que apresentar o evento e o segredo passados na linha de comando.
    /// </summary>
    internal sealed class PluginSocketServer : IAsyncDisposable
    {
        private const int MaxRegistrationBytes = 4 * 1024;
        private const int MaxPendingConnections = 8;
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

        private readonly string _registerEvent;
        private readonly string _uuid;
        private readonly int _maxMessageBytes;
        private readonly TimeSpan _handshakeTimeout;
        private readonly Func<string, Task> _onMessage;
        private readonly Action<string> _log;
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TaskCompletionSource _registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private WebApplication? _app;
        private WebSocket? _plugin;
        private int _claimed;
        private int _pending;

        public PluginSocketServer(string registerEvent, string uuid, int maxMessageBytes, TimeSpan handshakeTimeout,
            Func<string, Task> onMessage, Action<string> log)
        {
            _registerEvent = registerEvent;
            _uuid = uuid;
            _maxMessageBytes = maxMessageBytes;
            _handshakeTimeout = handshakeTimeout;
            _onMessage = onMessage;
            _log = log;
        }

        public int Port { get; private set; }
        public Task Registered => _registered.Task;
        /// <summary>Completa quando a conexao registrada acaba.</summary>
        public Task Disconnected => _disconnected.Task;

        /// <summary>
        /// Chamado logo apos o registro e antes de ler qualquer outra mensagem do plugin.
        /// </summary>
        public Func<Task>? OnRegistered { get; set; }

        public async Task StartAsync(CancellationToken cancellation)
        {
            // Builder vazio: nao le appsettings nem variaveis de ambiente, entao nada de fora
            // acrescenta um endpoint que nao seja o de loopback abaixo.
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
            {
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.MaxConcurrentUpgradedConnections = 32;
                options.Listen(IPAddress.Loopback, 0);
            });

            _app = builder.Build();
            _app.UseWebSockets();
            _app.Run(HandleAsync);
            await _app.StartAsync(cancellation).ConfigureAwait(false);

            var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();
            Port = new Uri(address).Port;
        }

        private async Task HandleAsync(HttpContext context)
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            // Navegador sempre manda Origin: assim uma pagina aberta no PC nem chega a conectar.
            // O cliente do SDK oficial (ws, no Node) nao manda.
            if (context.Request.Headers.ContainsKey("Origin") || Volatile.Read(ref _claimed) != 0)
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
            try
            {
                using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, context.RequestAborted);

                string? first;
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    handshake.CancelAfter(_handshakeTimeout);
                    first = await ReceiveAsync(socket, MaxRegistrationBytes, _log, handshake.Token).ConfigureAwait(false);
                }
                if (first == null) return;

                if (!IsExpectedRegistration(first) || Interlocked.CompareExchange(ref _claimed, 1, 0) != 0)
                {
                    _log("rejected a connection: invalid or duplicate registration");
                    await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "registration rejected").ConfigureAwait(false);
                    return;
                }

                Interlocked.Decrement(ref _pending);
                pending = false;
                _plugin = socket;
                try
                {
                    if (OnRegistered != null) await OnRegistered().ConfigureAwait(false);
                    _registered.TrySetResult();

                    while (await ReceiveAsync(socket, _maxMessageBytes, _log, lifetime.Token).ConfigureAwait(false) is { } message)
                        await _onMessage(message).ConfigureAwait(false);
                }
                finally
                {
                    _plugin = null;
                    _disconnected.TrySetResult();
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException)
            {
                _log("connection ended: " + e.Message);
            }
            finally
            {
                if (pending) Interlocked.Decrement(ref _pending);
            }
        }

        private bool IsExpectedRegistration(string message)
        {
            try
            {
                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;
                return root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String
                    && e.GetString() == _registerEvent
                    && root.TryGetProperty("uuid", out var u) && u.ValueKind == JsonValueKind.String
                    && CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(u.GetString()!), Encoding.UTF8.GetBytes(_uuid));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>Proxima mensagem de texto, ou null quando a conexao deve acabar.</summary>
        internal static async Task<string?> ReceiveAsync(WebSocket socket, int maxBytes, Action<string> log,
            CancellationToken cancellation)
        {
            var chunk = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(chunk.AsMemory(), cancellation).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseAsync(socket, WebSocketCloseStatus.NormalClosure, "bye").ConfigureAwait(false);
                    return null;
                }
                if (result.MessageType != WebSocketMessageType.Text)
                {
                    await CloseAsync(socket, WebSocketCloseStatus.InvalidMessageType, "text only").ConfigureAwait(false);
                    return null;
                }
                if (message.Length + result.Count > maxBytes)
                {
                    log($"closed a connection: message over {maxBytes} bytes");
                    await CloseAsync(socket, WebSocketCloseStatus.MessageTooBig, "message too big").ConfigureAwait(false);
                    return null;
                }
                message.Write(chunk, 0, result.Count);
                if (result.EndOfMessage) return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }

        internal static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string reason)
        {
            if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await socket.CloseOutputAsync(status, reason, timeout.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        /// <summary>false quando nao ha plugin conectado ou o envio falhou.</summary>
        public async Task<bool> SendAsync(string message)
        {
            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var socket = _plugin;
                if (socket is not { State: WebSocketState.Open }) return false;
                // Um plugin que parou de ler nao pode prender o host; o cancelamento aborta o socket.
                using var timeout = new CancellationTokenSource(SendTimeout);
                await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, timeout.Token)
                    .ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                _log("send failed: " + e.Message);
                return false;
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            if (_app == null) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await _app.StopAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }
}
