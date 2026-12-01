using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.AspNetCore.SignalR;
using System.Threading.Tasks;
using DroidDeck.Lib;

namespace DroidDeck.Hubs
{
    public class DeckHub : Hub
    {
        private readonly IServiceProvider _services;

        // Nº de clientes conectados. O SystemMonitorService usa isto pra NÃO ficar
        // fazendo broadcast e poll de mídia (WinRT caro) quando ninguém está ouvindo.
        private static int _connectedCount = 0;
        public static int ConnectedCount => Volatile.Read(ref _connectedCount);

        public DeckHub(IServiceProvider services)
        {
            _services = services;
        }

        // Ao conectar (ou reconectar), envia o estado atual de cada integração só para este
        // cliente, pra UI não ficar desatualizada após reconexão / reinício do backend.
        public override async Task OnConnectedAsync()
        {
            Interlocked.Increment(ref _connectedCount);
            // Idioma da conexao: ?lang= (o app manda) ou o Accept-Language (navegador).
            var http = Context.GetHttpContext();
            var language = http?.Request.Query["lang"].ToString() is { Length: > 0 } q
                ? L.LanguageOf(q)
                : L.LanguageOf(http?.Request.Headers.AcceptLanguage.ToString());
            Context.Items[LanguageKey] = language;
            L.Language = language;
            await Groups.AddToGroupAsync(Context.ConnectionId, LanguageGroup(language));
            // Manda a grade física atual (o configurador web a usa no lugar de um seletor manual).
            if (_services.GetService(typeof(Services.StreamDeckConfigService)) is Services.StreamDeckConfigService cfg)
            {
                try
                {
                    var layout = cfg.GetLayout();
                    await Clients.Caller.SendAsync("ReceiveLayoutUpdate",
                        new { rows = layout.Rows, columns = layout.Columns });
                }
                catch { }
            }
            // Estado de cada provedor com estado ao vivo (Discord, OBS, Tuya, timers...).
            if (_services.GetService(typeof(Services.ActionExecutorService)) is Services.ActionExecutorService executor)
            {
                foreach (var provider in executor.StatefulProviders)
                {
                    try { await Clients.Caller.SendAsync(provider.StateEvent, provider.GetState()); }
                    catch { }
                }
            }
            // Botoes de dois estados ligados e valores dos botoes de informacao.
            if (_services.GetService(typeof(Services.ButtonToggleService)) is Services.ButtonToggleService toggles)
            {
                try { await Clients.Caller.SendAsync(Services.ButtonToggleService.Event, toggles.GetState()); }
                catch { }
            }
            if (_services.GetService(typeof(Services.InfoService)) is Services.InfoService info)
            {
                try
                {
                    await Clients.Caller.SendAsync(Services.InfoService.Event, info.GetState());
                    if (info.NowPlaying is { } np)
                        await Clients.Caller.SendAsync(Services.InfoService.NowPlayingEvent, np);
                }
                catch { }
            }
            // Perfil do app em foco, para o celular abrir ja no perfil certo.
            if (_services.GetService(typeof(Services.ForegroundWatcher)) is Services.ForegroundWatcher fg)
            {
                try { await Clients.Caller.SendAsync(Services.ForegroundWatcher.Event, fg.GetState()); }
                catch { }
            }
            await base.OnConnectedAsync();
        }

        /// <summary>O app trocou de idioma: passa a receber no novo e ja recebe os textos traduzidos.</summary>
        public async Task SetLanguage(string language)
        {
            language = L.LanguageOf(language);
            if (Context.Items.TryGetValue(LanguageKey, out var old) && old is string o)
            {
                if (o == language) return;
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, LanguageGroup(o));
            }
            Context.Items[LanguageKey] = language;
            L.Language = language;
            await Groups.AddToGroupAsync(Context.ConnectionId, LanguageGroup(language));
            if (_services.GetService(typeof(Services.InfoService)) is Services.InfoService info)
            {
                try { await Clients.Caller.SendAsync(Services.InfoService.Event, info.GetState()); }
                catch { }
            }
        }

        private const string LanguageKey = "lang";

        /// <summary>Um grupo por arquivo de idioma.</summary>
        public static IReadOnlyList<string> Languages => L.Languages;

        public static string LanguageGroup(string language) => "lang:" + language;

        /// <summary>
        /// Tecla em modo "segurar": o app chama ao encostar o dedo e o <see cref="ReleaseKey"/>
        /// ao tirar. Vem o id do botao, nao a tecla: o servidor le a acao do perfil salvo,
        /// como no /press, entao o celular nao escolhe o que e digitado (ActionPolicy).
        /// </summary>
        public void HoldKey(string buttonId)
        {
            if (FindHoldKey(buttonId) is ushort vk)
                Lib.Input.HeldKeys.Shared.Down(Context.ConnectionId, vk);
            else if (FindHoldMute(buttonId) is { } parameter)
                MicHold?.Down(Context.ConnectionId, parameter);
        }

        public void ReleaseKey(string buttonId)
        {
            if (FindHoldKey(buttonId) is ushort vk)
                Lib.Input.HeldKeys.Shared.Up(Context.ConnectionId, vk);
            else if (FindHoldMute(buttonId) is { } parameter)
                MicHold?.Up(Context.ConnectionId, parameter);
        }

        /// <summary>
        /// Botao de plugin segurado: o plugin recebe keyDown agora e keyUp no
        /// <see cref="ReleasePlugin"/>. Vem o id do botao: a acao e a do perfil salvo, como no
        /// /press. Um botao com toque longo ou duplo e apertado uma vez, sem segurar.
        /// </summary>
        public void HoldPlugin(string buttonId) => PluginHold?.Down(Context.ConnectionId, buttonId);

        /// <summary>O app avisa que o dedo continua na tecla; sem isso o PC a solta no prazo.</summary>
        public void KeepPlugin(string buttonId) => PluginHold?.Keep(Context.ConnectionId, buttonId);

        public void ReleasePlugin(string buttonId) => PluginHold?.Up(Context.ConnectionId, buttonId);

        /// <summary>
        /// Dial de um plugin girado (ticks positivos no sentido horario). Apertar o dial e o
        /// <see cref="HoldPlugin"/> e o <see cref="ReleasePlugin"/>. Vem o id do botao: a acao
        /// e a do perfil salvo.
        /// </summary>
        public void RotatePlugin(string buttonId, int ticks)
        {
            if (AllowDialInput()) Plugins?.Rotate(buttonId, ticks);
        }

        /// <summary>Toque na tela do dial, na posicao (0 a 200, 0 a 100); hold = toque demorado.</summary>
        public void TouchPlugin(string buttonId, int x, int y, bool hold)
        {
            if (AllowDialInput()) Plugins?.Touch(buttonId, x, y, hold);
        }

        private const string DialGateKey = "dialGate";

        // O app manda no maximo uns 20 por segundo: o resto de uma conexao que dispara sem
        // parar e descartado antes de custar qualquer coisa ao PC.
        private bool AllowDialInput()
        {
            if (!Context.Items.TryGetValue(DialGateKey, out var value) || value is not Lib.RateGate gate)
                Context.Items[DialGateKey] = gate = new Lib.RateGate(perSecond: 40, burst: 60);
            return gate.TryTake();
        }

        private Plugins.PluginManager? Plugins =>
            _services.GetService(typeof(Plugins.PluginManager)) as Plugins.PluginManager;

        private Plugins.PluginHoldService? PluginHold =>
            _services.GetService(typeof(Plugins.PluginHoldService)) as Plugins.PluginHoldService;

        private Integrations.MicHoldService? MicHold =>
            _services.GetService(typeof(Integrations.MicHoldService)) as Integrations.MicHoldService;

        private Integrations.CompanionIntegration? Companion =>
            _services.GetService(typeof(Integrations.CompanionIntegration)) as Integrations.CompanionIntegration;

        /// <summary>Tecla da superficie do Companion: o app manda ao encostar e ao soltar o dedo.</summary>
        public Task CompanionKey(int key, bool pressed) =>
            Companion?.SetKeyAsync(Context.ConnectionId, key, pressed) ?? Task.CompletedTask;

        /// <summary>Parametro de mudo de um botao "cortar enquanto segura" do Voicemeeter.</summary>
        private string? FindHoldMute(string buttonId)
        {
            if (string.IsNullOrEmpty(buttonId)) return null;
            if (_services.GetService(typeof(Services.StreamDeckConfigService)) is not Services.StreamDeckConfigService cfg)
                return null;
            var action = cfg.GetProfiles()
                .SelectMany(p => p.Buttons ?? new List<Models.DeckButton>())
                .FirstOrDefault(b => b.Id == buttonId)?.Action;
            return action == null ? null : Integrations.VoicemeeterProvider.HoldMuteParameter(action);
        }

        private ushort? FindHoldKey(string buttonId)
        {
            if (string.IsNullOrEmpty(buttonId)) return null;
            if (_services.GetService(typeof(Services.StreamDeckConfigService)) is not Services.StreamDeckConfigService cfg)
                return null;
            var action = cfg.GetProfiles()
                .SelectMany(p => p.Buttons ?? new List<Models.DeckButton>())
                .FirstOrDefault(b => b.Id == buttonId)?.Action;
            if (action == null || !IsKeyType(action.Type)) return null;
            if (action.Parameters.TryGetValue("mode", out var mode) && mode is { Length: > 0 } &&
                !string.Equals(mode, "hold", StringComparison.OrdinalIgnoreCase))
                return null;
            return action.Parameters.TryGetValue("key", out var key) &&
                   Lib.Input.KeyboardInput.TryResolveKey(key, out var vk) ? vk : null;
        }

        private static bool IsKeyType(string? type) =>
            type != null && (type.Equals("key", StringComparison.OrdinalIgnoreCase) ||
                             type.Equals("keyboard_key", StringComparison.OrdinalIgnoreCase) ||
                             type.Equals("send_key", StringComparison.OrdinalIgnoreCase));

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            // Celular que caiu com o dedo numa tecla: solta so as dele.
            Lib.Input.HeldKeys.Shared.ReleaseOwner(Context.ConnectionId);
            MicHold?.ReleaseOwner(Context.ConnectionId);
            PluginHold?.ReleaseOwner(Context.ConnectionId);
            Companion?.ReleaseOwner(Context.ConnectionId);
            Interlocked.Decrement(ref _connectedCount);
            await base.OnDisconnectedAsync(exception);
        }
    }

    public static class LocalizedHubExtensions
    {
        /// <summary>
        /// Envia para cada grupo de idioma a sua versao: payload() roda com L.Language daquele
        /// idioma, entao L.T e L.Text dentro dele saem traduzidos.
        /// </summary>
        public static async Task SendLocalizedAsync(this IHubContext<DeckHub> hub, string method, Func<object?> payload)
        {
            var previous = L.Language;
            try
            {
                foreach (var language in DeckHub.Languages)
                {
                    L.Language = language;
                    await hub.Clients.Group(DeckHub.LanguageGroup(language)).SendAsync(method, payload());
                }
            }
            finally
            {
                L.Language = previous;
            }
        }
    }
}
