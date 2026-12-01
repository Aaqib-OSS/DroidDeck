using System.Threading.Tasks;
using DroidDeck.Actions;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// Botao com uma acao de um plugin do Stream Deck (experimental). Parametros: "plugin" (id
    /// do plugin) e "action" (UUID da acao). As configuracoes da acao nao ficam no botao: o PC
    /// as guarda cifradas (ver PluginDataStore).
    ///
    /// Privilegiada (ActionPolicy): roda codigo de terceiros no PC, so nasce no configurador.
    /// </summary>
    public class PluginActionProvider : IStatefulActionProvider
    {
        private readonly PluginManager _plugins;

        public PluginActionProvider(PluginManager plugins) => _plugins = plugins;

        public string Type => PluginManager.ActionType;

        /// <summary>Com os plugins desligados o tipo nem aparece no editor.</summary>
        public bool Listed => _plugins.Enabled;

        public string StateEvent => PluginLooks.StateEvent;

        public object GetState() => _plugins.GetState();

        public ActionSchema Describe() => new()
        {
            Type = Type,
            Title = "Plugin (experimental)",
            Icon = "extension",
            Category = "Utilidades",
            Description = "Uma ação de um plugin do Stream Deck instalado no PC.",
            Fields =
            {
                ActionField.Dynamic(PluginManager.PluginParameter, "Plugin", "/api/plugins/options/plugins"),
                ActionField.Dynamic(PluginManager.ActionParameter, "Ação do plugin",
                    "/api/plugins/options/actions?plugin={plugin}"),
            },
        };

        public Task ExecuteAsync(ActionContext context)
        {
            // Num passo, a multi-acao espera o plugin receber o toque; num toque simples,
            // quem apertou nao espera pelo plugin.
            if (context.Step is { } step)
                return _plugins.PressStepAsync(context.ButtonId, context.Action, step.Multi, step.Index);
            _ = _plugins.Press(context.ButtonId, context.Action);
            return Task.CompletedTask;
        }
    }
}
