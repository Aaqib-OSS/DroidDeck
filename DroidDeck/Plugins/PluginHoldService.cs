using DroidDeck.Models;
using DroidDeck.Services;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// Segurar um botao de plugin: o plugin recebe keyDown quando o dedo encosta e keyUp quando
    /// sai. O cliente manda so o id do botao; a acao sai do perfil salvo (ActionPolicy).
    ///
    /// Regra: so segura o botao em que tudo o que o toque roda e acao de plugin e que nao tem
    /// toque longo nem toque duplo (para distinguir os gestos, o toque so pode ser enviado
    /// depois que o dedo sai ou o prazo passa). Nos outros, o toque chega ao plugin como
    /// keyDown seguido de keyUp.
    ///
    /// Como numa tecla fisica, um segundo cliente no mesmo botao entra no mesmo aperto: o
    /// plugin nao recebe outro keyDown, um botao de dois estados nao alterna de novo, e o
    /// keyUp sai quando o ultimo soltar. Conexao que cai, prazo sem aviso e teto de tempo
    /// tambem soltam (ver PluginRunner).
    /// </summary>
    public sealed class PluginHoldService
    {
        private readonly StreamDeckConfigService _profiles;
        private readonly ButtonToggleService _toggles;
        private readonly ActionExecutorService _executor;
        private readonly PluginManager _plugins;
        // Dois clientes no mesmo instante: so um escolhe a acao (e alterna o botao).
        private readonly object _lock = new();

        public PluginHoldService(StreamDeckConfigService profiles, ButtonToggleService toggles,
            ActionExecutorService executor, PluginManager plugins)
        {
            _profiles = profiles;
            _toggles = toggles;
            _executor = executor;
            _plugins = plugins;
        }

        /// <summary>O botao pode ser segurado de verdade?</summary>
        /// <remarks>Um dial sempre pode: apertar e girar sao gestos proprios dele.</remarks>
        public static bool CanHold(DeckButton button) => PluginManager.IsDial(button) ||
            button.LongPressAction == null && button.DoubleTapAction == null
            && PluginManager.IsPluginAction(button.Action)
            && (!button.Toggle || button.ActiveAction == null || PluginManager.IsPluginAction(button.ActiveAction));

        public void Down(string owner, string? buttonId)
        {
            if (string.IsNullOrEmpty(buttonId)) return;
            lock (_lock)
            {
                if (_plugins.JoinHold(owner, buttonId)) return;
                var button = _profiles.GetProfiles()
                    .SelectMany(p => p.Buttons ?? new List<DeckButton>())
                    .FirstOrDefault(b => b.Id == buttonId);
                if (button == null) return;
                // Um dial nao tem dois estados: o aperto e sempre o da acao dele.
                var action = button.Toggle && !PluginManager.IsDial(button) ? _toggles.Press(button) : button.Action;
                if (action == null) return;
                if (CanHold(button)) _plugins.HoldDown(owner, button.Id, action);
                // O app estava com o deck velho: o toque nao se perde, vale como um toque comum.
                // Sem esperar: a conexao nao fica presa a uma multi-acao demorada.
                else _ = _executor.ExecuteActionAsync(action, button.Id);
            }
        }

        public void Keep(string owner, string? buttonId)
        {
            if (!string.IsNullOrEmpty(buttonId)) _plugins.KeepHold(owner, buttonId);
        }

        public void Up(string owner, string? buttonId)
        {
            if (!string.IsNullOrEmpty(buttonId)) _plugins.ReleaseHold(owner, buttonId);
        }

        public void ReleaseOwner(string owner) => _plugins.ReleaseHoldOwner(owner);
    }
}
