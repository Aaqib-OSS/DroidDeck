using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DroidDeck.Actions;
using DroidDeck.Actions.Providers;
using DroidDeck.Models;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>Um gerente com o servico que segura teclas, como o hub o usa.</summary>
    internal sealed class HoldRig : IAsyncDisposable
    {
        public PluginRig Rig { get; }
        public PluginHoldService Holds { get; private set; } = null!;
        public ButtonToggleService Toggles { get; } = new(NullLogger<ButtonToggleService>.Instance);

        private HoldRig(PluginRig rig) => Rig = rig;

        public static async Task<HoldRig> StartedAsync(Func<PluginManagerOptions, PluginManagerOptions>? options = null,
            byte[]? package = null)
        {
            var rig = new PluginRig();
            if (options != null) rig.Options = options(rig.Options);
            await rig.StartAsync();
            await rig.Manager.SetEnabledAsync(true);
            await rig.InstallAsync(package);
            var hold = new HoldRig(rig);
            var executor = new ActionExecutorService(NullLogger<ActionExecutorService>.Instance,
                new IActionProvider[] { new PluginActionProvider(rig.Manager) });
            hold.Holds = new PluginHoldService(rig.Profiles, hold.Toggles, executor, rig.Manager);
            return hold;
        }

        public ValueTask DisposeAsync() => Rig.DisposeAsync();
    }

    public class PluginHoldTests
    {
        // Os ids sao unicos por teste: o estado dos botoes de dois estados mora num arquivo.
        private static string NewId() => "hold-" + Guid.NewGuid().ToString("N");

        private static string[] Keys(FakePlugin plugin) => plugin.Events("keyDown", "keyUp").ToArray();

        private static async Task<(HoldRig hold, FakePlugin plugin, string id, string context)> OneButtonAsync(
            Func<PluginManagerOptions, PluginManagerOptions>? options = null)
        {
            var hold = await HoldRig.StartedAsync(options);
            var id = NewId();
            hold.Rig.Save(PluginRig.Button(id));
            var context = PluginRig.Context(id);
            var plugin = await hold.Rig.AppearedAsync(context);
            return (hold, plugin, id, context);
        }

        [Fact]
        public async Task KeyDownAoEncostar_KeyUpSoAoSoltar()
        {
            var (hold, plugin, id, context) = await OneButtonAsync();
            await using var _ = hold;

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 1, "keyDown");
            await Task.Delay(300);
            Assert.Equal(new[] { "keyDown:" + context }, Keys(plugin));

            hold.Holds.Up("celular", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 2, "keyUp");
            // Soltar de novo nao manda nada.
            hold.Holds.Up("celular", id);
            await Task.Delay(200);
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context }, Keys(plugin));
        }

        [Fact]
        public async Task DoisClientes_UmSoAperto_SobeQuandoOUltimoSolta()
        {
            var (hold, plugin, id, context) = await OneButtonAsync();
            await using var _ = hold;

            hold.Holds.Down("a", id);
            hold.Holds.Down("b", id);
            hold.Holds.Down("a", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 1, "keyDown");
            hold.Holds.Up("a", id);
            // Quem nao segura nao solta a dos outros.
            hold.Holds.Up("intruso", id);
            await Task.Delay(250);
            Assert.Equal(new[] { "keyDown:" + context }, Keys(plugin));

            hold.Holds.Up("b", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 2, "keyUp");
        }

        [Fact]
        public async Task ConexaoQueCai_SoltaSoAsTeclasDela()
        {
            await using var hold = await HoldRig.StartedAsync();
            var (first, second) = (NewId(), NewId());
            hold.Rig.Save(PluginRig.Button(first), PluginRig.Button(second, column: 1));
            var plugin = await hold.Rig.AppearedAsync(PluginRig.Context(second));

            hold.Holds.Down("caiu", first);
            hold.Holds.Down("ficou", second);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 2, "both keys");
            hold.Holds.ReleaseOwner("caiu");

            await hold.Rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "keyUp");
            await Task.Delay(200);
            Assert.Equal(new[] { "keyUp:" + PluginRig.Context(first) }, plugin.Events("keyUp").ToArray());
        }

        [Fact]
        public async Task SemAvisoDoDono_ATeclaSobeNoPrazo_ComAvisoContinua()
        {
            var (hold, plugin, id, _) = await OneButtonAsync(o => o with { HoldLease = TimeSpan.FromMilliseconds(500) });
            await using var __ = hold;

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 1, "keyDown");
            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(100);
                hold.Holds.Keep("celular", id);
            }
            // Um aviso de quem nao segura nao vale.
            hold.Holds.Keep("outro", id);
            Assert.Empty(plugin.Events("keyUp"));

            await hold.Rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "the lease to expire");
            // Um aviso atrasado nao aperta de novo.
            hold.Holds.Keep("celular", id);
            await Task.Delay(200);
            Assert.Single(plugin.Events("keyDown"));
        }

        [Fact]
        public async Task TetoDeTempo_SoltaMesmoComAvisos()
        {
            var (hold, plugin, id, _) = await OneButtonAsync(o => o with { HoldMax = TimeSpan.FromMilliseconds(500) });
            await using var __ = hold;

            hold.Holds.Down("celular", id);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (plugin.Events("keyUp").Count == 0)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), "the key was never released");
                hold.Holds.Keep("celular", id);
                await Task.Delay(50);
            }
            Assert.True(clock.Elapsed > TimeSpan.FromMilliseconds(300));
            Assert.Single(plugin.Events("keyDown"));
        }

        [Fact]
        public async Task ToqueDuranteOAperto_EIgnorado()
        {
            var (hold, plugin, id, context) = await OneButtonAsync();
            await using var _ = hold;

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 1, "keyDown");
            hold.Rig.Press(id);
            await Task.Delay(300);
            Assert.Equal(new[] { "keyDown:" + context }, Keys(plugin));
            hold.Holds.Up("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "keyUp");
        }

        [Fact]
        public async Task ApagarOuMoverOBotao_SoltaAntesDoWillDisappear()
        {
            await using var hold = await HoldRig.StartedAsync();
            var id = NewId();
            var anchor = PluginRig.Button("anchor", row: 2);
            var context = PluginRig.Context(id);
            hold.Rig.Save(anchor, PluginRig.Button(id));
            var plugin = await hold.Rig.AppearedAsync(context);

            // Renomear nao solta.
            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 1, "keyDown");
            hold.Rig.Save(anchor, PluginRig.Button(id, label: "Meu"));
            await Task.Delay(300);
            Assert.Empty(plugin.Events("keyUp"));

            string[] Mine() => plugin.Events("keyDown", "keyUp", "willDisappear").Where(e => e.EndsWith(context)).ToArray();
            hold.Rig.Save(anchor, PluginRig.Button(id, column: 3));
            await hold.Rig.UntilAsync(() => plugin.Events("willAppear").Count(e => e.EndsWith(context)) == 2, "the move");
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context, "willDisappear:" + context }, Mine());
            // O dedo continua la e solta depois: nada a mais.
            hold.Holds.Up("celular", id);

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 2, "second keyDown");
            hold.Rig.Save(anchor);
            await hold.Rig.UntilAsync(() => Mine().Count(e => e.StartsWith("willDisappear")) == 2, "the delete");
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context, "willDisappear:" + context },
                Mine().Skip(3).ToArray());
        }

        [Fact]
        public async Task ReiniciarOPlugin_SoltaNoProcessoVelho_ONovoNaoRecebeKeyUpSolto()
        {
            var (hold, plugin, id, context) = await OneButtonAsync();
            await using var _ = hold;
            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 1, "keyDown");

            Assert.True(hold.Rig.Manager.Restart(PluginZip.Id));
            await hold.Rig.UntilAsync(() => hold.Rig.Launcher.Launched.Count == 2, "the new process");
            var next = await hold.Rig.AppearedAsync(context);
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context, "willDisappear:" + context },
                plugin.Events("keyDown", "keyUp", "willDisappear").ToArray());

            hold.Holds.Up("celular", id);
            await Task.Delay(300);
            Assert.Empty(Keys(next));

            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => next.Events("keyDown").Count == 1, "keyDown on the new process");
        }

        [Fact]
        public async Task PluginQueCai_OApertoAcaba_EOProximoFunciona()
        {
            var (hold, plugin, id, context) = await OneButtonAsync();
            await using var _ = hold;
            hold.Holds.Down("a", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 1, "keyDown");

            plugin.Crash();
            await hold.Rig.UntilAsync(() => hold.Rig.Launcher.Launched.Count == 2, "the restart");
            var next = await hold.Rig.AppearedAsync(context);
            // Outro cliente aperta sem o primeiro ter soltado: e um aperto novo.
            hold.Holds.Down("b", id);
            await hold.Rig.UntilAsync(() => next.Events("keyDown").Count == 1, "keyDown on the new process");
            hold.Holds.Up("b", id);
            await hold.Rig.UntilAsync(() => next.Events("keyUp").Count == 1, "keyUp");
        }

        [Theory]
        [InlineData("feature")]
        [InlineData("plugin")]
        [InlineData("shutdown")]
        public async Task DesligarComTeclaApertada_Solta(string how)
        {
            var (hold, plugin, id, context) = await OneButtonAsync();
            await using var _ = hold;
            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => plugin.Events("keyDown").Count == 1, "keyDown");

            if (how == "feature") await hold.Rig.Manager.SetEnabledAsync(false);
            else if (how == "plugin") await hold.Rig.Manager.SetPluginEnabledAsync(PluginZip.Id, false);
            else await hold.Rig.StopAsync();

            await hold.Rig.UntilAsync(() => plugin.Disposed, "the stop");
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context, "willDisappear:" + context },
                plugin.Events("keyDown", "keyUp", "willDisappear").ToArray());
        }

        [Fact]
        public async Task SoltouAntesDeOPluginSubir_ChegaApertarESoltarNaOrdem()
        {
            await using var hold = await HoldRig.StartedAsync();
            var id = NewId();
            hold.Rig.Save(PluginRig.Button(id));

            hold.Holds.Down("celular", id);
            hold.Holds.Up("celular", id);

            var plugin = await hold.Rig.AppearedAsync(PluginRig.Context(id));
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 2, "down and up");
            var context = PluginRig.Context(id);
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context }, Keys(plugin));
        }

        [Theory]
        [InlineData("longPress")]
        [InlineData("doubleTap")]
        public async Task ComToqueLongoOuDuplo_NaoSegura_ValeComoUmToque(string gesture)
        {
            await using var hold = await HoldRig.StartedAsync();
            var id = NewId();
            var button = PluginRig.Button(id);
            var other = new DeckAction { Type = "media" };
            if (gesture == "longPress") button.LongPressAction = other;
            else button.DoubleTapAction = other;
            Assert.False(PluginHoldService.CanHold(button));
            hold.Rig.Save(button);
            var context = PluginRig.Context(id);
            var plugin = await hold.Rig.AppearedAsync(context);

            // Um app com o deck velho ainda pede para segurar: o toque nao se perde.
            hold.Holds.Down("celular", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 2, "a tap");
            hold.Holds.Up("celular", id);
            await Task.Delay(200);
            Assert.Equal(new[] { "keyDown:" + context, "keyUp:" + context }, Keys(plugin));
        }

        [Fact]
        public void SoSeguraQuandoTudoQueOToqueRodaEDePlugin()
        {
            var button = PluginRig.Button("x");
            Assert.True(PluginHoldService.CanHold(button));
            button.Toggle = true;
            Assert.True(PluginHoldService.CanHold(button));
            button.ActiveAction = PluginRig.Action(PluginZip.Toggle);
            Assert.True(PluginHoldService.CanHold(button));
            button.ActiveAction = new DeckAction { Type = "media" };
            Assert.False(PluginHoldService.CanHold(button));
            Assert.False(PluginHoldService.CanHold(new DeckButton { Action = new DeckAction { Type = "multi" } }));
            Assert.False(PluginHoldService.CanHold(new DeckButton()));
        }

        [Fact]
        public async Task DoisEstados_UmAlternarPorAperto_SolteAInstanciaQueApertou()
        {
            await using var hold = await HoldRig.StartedAsync();
            var id = NewId();
            var button = PluginRig.Button(id);
            button.Toggle = true;
            button.ActiveAction = PluginRig.Action(PluginZip.Toggle);
            hold.Rig.Save(button);
            var off = PluginRig.Context(id);
            var on = PluginRig.Context(id, PluginZip.Toggle, "active");
            var plugin = await hold.Rig.AppearedAsync(on);

            hold.Holds.Down("a", id);
            // O segundo cliente entra no mesmo aperto: nao alterna nem escolhe a outra acao.
            hold.Holds.Down("b", id);
            Assert.True(hold.Toggles.IsOn(id));
            hold.Holds.Up("a", id);
            hold.Holds.Up("b", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 2, "first press");

            hold.Holds.Down("a", id);
            hold.Holds.Up("a", id);
            await hold.Rig.UntilAsync(() => Keys(plugin).Length == 4, "second press");
            Assert.False(hold.Toggles.IsOn(id));
            Assert.Equal(new[] { "keyDown:" + off, "keyUp:" + off, "keyDown:" + on, "keyUp:" + on }, Keys(plugin));
        }

        [Fact]
        public async Task BotaoQueNaoExisteOuPluginAusente_NaoFazNada()
        {
            var (hold, plugin, id, _) = await OneButtonAsync();
            await using var __ = hold;
            hold.Holds.Down("celular", "nao-existe");
            hold.Holds.Down("celular", "");
            hold.Holds.Up("celular", "nao-existe");
            var ghost = NewId();
            var missing = new DeckButton { Id = ghost, Column = 1, Action = PluginRig.Action("com.x.a", "com.x") };
            hold.Rig.Save(PluginRig.Button(id), missing);
            hold.Holds.Down("celular", ghost);
            await hold.Rig.UntilAsync(() => hold.Rig.Sent.Any(s =>
                s.payload is PluginFeedbackMessage { Kind: "alert" } f && f.ButtonId == ghost), "the alert");
            Assert.Empty(Keys(plugin));
        }

        [Fact]
        public void OEstadoDosPlugins_AvisaQueOPcSabeSegurar()
        {
            var json = JsonSerializer.Serialize(new PluginDeckState(true, new()),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Assert.Contains("\"hold\":true", json);
        }
    }

    public class PluginMultiActionTests
    {
        private static string NewId() => "multi-" + Guid.NewGuid().ToString("N");

        private static string Step(string action, string? id = null, int? state = null, int delayMs = 0)
        {
            var parameters = new System.Collections.Generic.Dictionary<string, string>
            {
                ["plugin"] = PluginZip.Id, ["action"] = action,
            };
            if (id != null) parameters["instance"] = id;
            if (state != null) parameters["state"] = state.Value.ToString();
            return JsonSerializer.Serialize(new { type = "plugin", parameters, delayMs });
        }

        private static DeckButton Multi(string id, params string[] steps) => new()
        {
            Id = id, Column = 1,
            Action = new DeckAction { Type = "multi", Parameters = new() { ["steps"] = "[" + string.Join(",", steps) + "]" } },
        };

        private static string StepContext(string button, string action, string key, string slot = "tap") =>
            PluginDataStore.Context(button, slot + ":" + key, PluginZip.Id, action);

        private static ActionExecutorService Executor(PluginRig rig) =>
            new(NullLogger<ActionExecutorService>.Instance, new IActionProvider[]
            {
                new PluginActionProvider(rig.Manager),
                new MultiProvider(NullLogger<MultiProvider>.Instance,
                    new Conditions(new ServiceCollection().BuildServiceProvider())),
            });

        private static Task RunAsync(PluginRig rig, string id) => Executor(rig).ExecuteActionAsync(
            rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.First(b => b.Id == id).Action!, id);

        private static Task Appeared(PluginRig rig, string context) => rig.UntilAsync(
            () => rig.Launcher.Launched.LastOrDefault() is { } p && p.Events("willAppear").Contains("willAppear:" + context),
            "willAppear " + context);

        [Fact]
        public async Task Passo_ApareceSemCoordenadas_ERecebeOEstadoEscolhido()
        {
            await using var rig = await PluginRig.StartedAsync();
            var id = NewId();
            rig.Save(Multi(id, Step(PluginZip.Toggle, "s1", state: 1), Step(PluginZip.Counter, "s2")));
            var first = StepContext(id, PluginZip.Toggle, "i-s1");
            var second = StepContext(id, PluginZip.Counter, "i-s2");
            await Appeared(rig, first);
            await Appeared(rig, second);
            var plugin = rig.Launcher.Current;

            var appear = plugin.Last("willAppear", first)["payload"]!.AsObject();
            Assert.True((bool)appear["isInMultiAction"]!);
            Assert.False(appear.ContainsKey("coordinates"));
            Assert.False(appear.ContainsKey("userDesiredState"));

            await RunAsync(rig, id);
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 2, "both steps");
            // Na ordem dos passos, cada um inteiro antes do seguinte.
            Assert.Equal(new[] { "keyDown:" + first, "keyUp:" + first, "keyDown:" + second, "keyUp:" + second },
                plugin.Events("keyDown", "keyUp").ToArray());
            foreach (var name in new[] { "keyDown", "keyUp" })
            {
                var payload = plugin.Last(name, first)["payload"]!.AsObject();
                Assert.True((bool)payload["isInMultiAction"]!);
                Assert.False(payload.ContainsKey("coordinates"));
                Assert.Equal(1, (int)payload["userDesiredState"]!);
                // Sem estado escolhido numa acao de varios estados: o primeiro.
                Assert.Equal(0, (int)plugin.Last(name, second)["payload"]!["userDesiredState"]!);
            }
            // Sem tecla: nem titulo, nem visual, e o host nao alterna o estado sozinho.
            Assert.Empty(plugin.Events("titleParametersDidChange"));
            Assert.Null(rig.Look(id));
            Assert.Empty(rig.Manager.GetState().Buttons);
            Assert.Equal(0, rig.Manager.Store(PluginZip.Id).Get(first)!.State);
        }

        [Fact]
        public async Task EstadoForaDoIntervalo_EUmEstadoSo()
        {
            var files = PluginZip.Files(PluginZip.Manifest().Replace(
                "\"States\": [ { \"Image\": \"imgs/even\" }, { \"Image\": \"imgs/odd\" } ] }",
                "\"States\": [ { \"Image\": \"imgs/even\" } ] }"));
            await using var rig = await PluginRig.StartedAsync(install: false);
            await rig.InstallAsync(PluginZip.Build(files));
            var id = NewId();
            rig.Save(Multi(id, Step(PluginZip.Toggle, "um", state: 1), Step(PluginZip.Counter, "dois", state: 9)));
            var single = StepContext(id, PluginZip.Toggle, "i-um");
            var clamped = StepContext(id, PluginZip.Counter, "i-dois");
            await Appeared(rig, single);
            await Appeared(rig, clamped);

            await RunAsync(rig, id);
            var plugin = rig.Launcher.Current;
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 2, "both steps");

            Assert.False(plugin.Last("keyDown", single)["payload"]!.AsObject().ContainsKey("userDesiredState"));
            Assert.Equal(1, (int)plugin.Last("keyDown", clamped)["payload"]!["userDesiredState"]!);
        }

        [Fact]
        public async Task AcaoQueNaoAceitaMultiAcao_NaoGanhaInstanciaNemRoda()
        {
            var files = PluginZip.Files(PluginZip.Manifest().Replace(
                "\"Name\": \"Toggle\",", "\"Name\": \"Toggle\", \"SupportedInMultiActions\": false,"));
            await using var rig = await PluginRig.StartedAsync(install: false);
            await rig.InstallAsync(PluginZip.Build(files));
            Assert.False(rig.Info.Actions.Single(a => a.Id == PluginZip.Toggle).SupportedInMultiActions);
            Assert.True(rig.Info.Actions.Single(a => a.Id == PluginZip.Counter).SupportedInMultiActions);
            var id = NewId();
            rig.Save(Multi(id, Step(PluginZip.Toggle, "no"), Step(PluginZip.Counter, "yes")));
            var allowed = StepContext(id, PluginZip.Counter, "i-yes");
            await Appeared(rig, allowed);

            await RunAsync(rig, id);
            var plugin = rig.Launcher.Current;
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "the allowed step");

            Assert.Equal(new[] { "willAppear:" + allowed }, plugin.Events("willAppear").ToArray());
            Assert.Equal(new[] { "keyDown:" + allowed, "keyUp:" + allowed }, plugin.Events("keyDown", "keyUp").ToArray());
            await rig.UntilAsync(() => rig.Sent.Any(s => s.payload is PluginFeedbackMessage { Kind: "alert", Slot: "tap" }),
                "the alert on the button");
        }

        [Fact]
        public async Task PassosIguais_TemConfiguracoesProprias_QueSeguemOIdDoPasso()
        {
            await using var rig = await PluginRig.StartedAsync();
            var id = NewId();
            rig.Save(Multi(id, Step(PluginZip.Counter, "a"), Step(PluginZip.Counter, "b")));
            var a = StepContext(id, PluginZip.Counter, "i-a");
            var b = StepContext(id, PluginZip.Counter, "i-b");
            await Appeared(rig, a);
            await Appeared(rig, b);
            var plugin = rig.Launcher.Current;
            await plugin.CommandAsync("setSettings", a, new() { ["quem"] = "a" });
            var store = rig.Manager.Store(PluginZip.Id);
            await rig.UntilAsync(() => (string?)store.Get(a)!.Settings["quem"] == "a", "the settings");

            // Trocar a ordem nao troca as configuracoes, e ninguem sai da "tecla".
            rig.Save(Multi(id, Step(PluginZip.Counter, "b"), Step(PluginZip.Counter, "a")));
            await Task.Delay(300);
            Assert.Empty(plugin.Events("willDisappear"));
            Assert.Equal("a", (string?)store.Get(a)!.Settings["quem"]);
            Assert.Empty(store.Get(b)!.Settings);
            await RunAsync(rig, id);
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 2, "both steps");
            Assert.Equal(new[] { "keyDown:" + b, "keyUp:" + b, "keyDown:" + a, "keyUp:" + a },
                plugin.Events("keyDown", "keyUp").ToArray());

            // A copia do botao leva as configuracoes dos passos.
            Assert.Equal(StreamDeckConfigService.CopyButtonResult.Ok,
                rig.Profiles.CopyButton(PluginRig.ProfileId, id, PluginRig.ProfileId, 2, 4, move: false));
            var copy = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.Single(x => x.Row == 2).Id;
            await Appeared(rig, StepContext(copy, PluginZip.Counter, "i-a"));
            Assert.Equal("a", (string?)store.Get(StepContext(copy, PluginZip.Counter, "i-a"))!.Settings["quem"]);
        }

        [Fact]
        public async Task SemIdOuComIdRepetido_CadaPassoTemASuaInstancia()
        {
            await using var rig = await PluginRig.StartedAsync();
            var id = NewId();
            rig.Save(Multi(id, Step(PluginZip.Counter), Step(PluginZip.Counter),
                Step(PluginZip.Counter, "x"), Step(PluginZip.Counter, "x")));
            var key = $"n-{PluginZip.Id}/{PluginZip.Counter}/";
            var contexts = new[]
            {
                StepContext(id, PluginZip.Counter, key + 0), StepContext(id, PluginZip.Counter, key + 1),
                StepContext(id, PluginZip.Counter, "i-x"), StepContext(id, PluginZip.Counter, key + 2),
            };
            foreach (var context in contexts) await Appeared(rig, context);

            await RunAsync(rig, id);
            var plugin = rig.Launcher.Current;
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 4, "all steps");
            Assert.Equal(contexts.Select(c => "keyDown:" + c).ToArray(), plugin.Events("keyDown").ToArray());
        }

        [Fact]
        public async Task MultiAcaoNoToqueLongo_RodaAInstanciaDaqueleGesto()
        {
            await using var rig = await PluginRig.StartedAsync();
            var id = NewId();
            var button = Multi(id, Step(PluginZip.Counter, "s"));
            button.LongPressAction = Multi(id, Step(PluginZip.Counter, "s")).Action;
            rig.Save(button);
            var held = StepContext(id, PluginZip.Counter, "i-s", "longPress");
            await Appeared(rig, held);
            var saved = rig.Profiles.GetProfile(PluginRig.ProfileId)!.Buttons.Single();

            await Executor(rig).ExecuteActionAsync(saved.LongPressAction!, id);

            var plugin = rig.Launcher.Current;
            await rig.UntilAsync(() => plugin.Events("keyUp").Count == 1, "the step");
            Assert.Equal(new[] { "keyDown:" + held, "keyUp:" + held }, plugin.Events("keyDown", "keyUp").ToArray());
        }

        [Fact]
        public async Task PluginQueNaoSobe_NaoPrendeAMultiAcao()
        {
            await using var rig = await PluginRig.StartedAsync(install: false);
            rig.Launcher.ExitImmediately = _ => 1;
            await rig.InstallAsync();
            var id = NewId();
            rig.Save(Multi(id, Step(PluginZip.Counter, "s")));
            await rig.UntilAsync(() => rig.Info.Status == "failed", "failed");

            await RunAsync(rig, id).WaitAsync(TimeSpan.FromSeconds(3));
        }

        [Fact]
        public void Remoto_NaoCriaNemMudaPassoDePlugin()
        {
            DeckProfile Profile(DeckButton b) => new() { Id = "p", Buttons = new() { b } };
            var saved = Profile(Multi("m", Step(PluginZip.Counter, "s", state: 0)));

            Assert.True(ActionPolicy.IsPrivileged(saved.Buttons[0].Action));
            Assert.Null(ActionPolicy.FindRemoteViolation(Profile(Multi("m", Step(PluginZip.Counter, "s", state: 0))), saved));
            // Trocar so o estado escolhido ou o id do passo ja e mudar a acao.
            Assert.NotNull(ActionPolicy.FindRemoteViolation(Profile(Multi("m", Step(PluginZip.Counter, "s", state: 1))), saved));
            Assert.NotNull(ActionPolicy.FindRemoteViolation(Profile(Multi("m", Step(PluginZip.Counter, "t", state: 0))), saved));
            Assert.NotNull(ActionPolicy.FindRemoteViolation(Profile(Multi("novo", Step(PluginZip.Counter))), saved));
            // Um passo nulo no JSON nao derruba a conferencia.
            Assert.True(ActionPolicy.IsPrivileged(Multi("n", "null", Step(PluginZip.Counter)).Action));
        }
    }
}
