import 'dart:async';
import 'dart:math' as math;

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../stream_deck/buttons/button_look.dart';
import 'plugin_dial_strip.dart';
import 'plugin_hold.dart';
import 'plugin_image.dart';
import 'plugin_key.dart';
import 'plugin_look_store.dart';
import 'plugin_models.dart';

/// Junta os giros antes de mandar ao PC: o primeiro vai na hora e os seguintes saem
/// somados, no máximo um envio por intervalo.
class PluginDialRotation {
  static const interval = Duration(milliseconds: 50);

  /// O máximo que o PC aceita num pedido.
  static const maxTicks = 24;

  /// Falso quando não há conexão com o PC.
  final bool Function(int ticks) send;
  final VoidCallback onFailed;
  int _pending = 0;
  Timer? _wait;

  PluginDialRotation({required this.send, required this.onFailed});

  void add(int ticks) {
    _pending = (_pending + ticks).clamp(-maxTicks, maxTicks);
    if (_wait == null) _flush();
  }

  void _flush() {
    _wait = null;
    final ticks = _pending;
    _pending = 0;
    if (ticks == 0) return;
    if (!send(ticks)) onFailed();
    _wait = Timer(interval, _flush);
  }

  void dispose() {
    _wait?.cancel();
    _wait = null;
    _pending = 0;
  }
}

/// Um botão que é um dial de plugin (Stream Deck +), com a tela em cima e os controles:
///
/// - tela: tocar = touchTap na posição; segurar = touchTap longo; arrastar **na vertical** =
///   girar (para cima, no sentido horário). Arrastar na horizontal continua trocando de
///   perfil.
/// - botões − e +: um passo por toque; segurando, repetem. Girar sem arrastar.
/// - botão do meio: apertar o dial (dialDown ao encostar, dialUp ao soltar). Segurando com
///   um dedo e girando com outro, o PC manda o giro como "apertado".
/// - teclado (navegador): setas giram, PageUp/PageDown giram 5, Enter ou espaço apertam,
///   T toca a tela (com Shift, toque longo). A roda do mouse gira.
///
/// Sem [live] (modo de edição e configurador) é só o desenho: o toque edita o botão.
class PluginDialButton extends StatefulWidget {
  final DeckButton button;
  final VoidCallback onTap;
  final VoidCallback onLongPress;
  final bool live;

  const PluginDialButton({
    super.key,
    required this.button,
    required this.onTap,
    required this.onLongPress,
    this.live = false,
  });

  /// Pixels de arrasto vertical por passo.
  static const dragStep = 16.0;

  /// Altura mínima da fileira de controles embaixo da tela.
  static const controlRow = 40.0;

  /// Largura da coluna de controles ao lado da tela, num botão largo.
  static const controlColumn = 44.0;

  @override
  State<PluginDialButton> createState() => _PluginDialButtonState();
}

class _PluginDialButtonState extends State<PluginDialButton> {
  late final _rotation = PluginDialRotation(send: _sendRotation, onFailed: _offline);
  final _hold = PluginHoldSender();
  final _focus = FocusNode(debugLabel: 'dial');
  AppLifecycleListener? _lifecycle;

  /// Quem está apertando o dial agora: o ponteiro, ou -1 para o teclado.
  int? _pressing;
  bool _focused = false;

  /// O foco veio de um clique: sem anel até alguém usar o teclado.
  bool _clicked = false;
  double _drag = 0;
  double _wheel = 0;

  SignalRService? get _service {
    try {
      return Injector.get<SignalRService>();
    } catch (_) {
      return null;
    }
  }

  @override
  void didUpdateWidget(PluginDialButton old) {
    super.didUpdateWidget(old);
    // Botão trocado (edição, perfil novo) com o dedo em cima: solta o dial antigo.
    if (old.button.id != widget.button.id || !widget.live || !isDialButton(widget.button)) {
      _release(rebuild: false);
    }
  }

  @override
  void dispose() {
    _lifecycle?.dispose();
    _release(rebuild: false);
    _rotation.dispose();
    _focus.dispose();
    super.dispose();
  }

  bool _sendRotation(int ticks) => _service?.rotatePlugin(widget.button.id, ticks) ?? false;

  void _offline() {
    if (!mounted) return;
    ScaffoldMessenger.maybeOf(context)
      ?..hideCurrentSnackBar()
      ..showSnackBar(SnackBar(
        content: Text(tr('O PC não respondeu. Confira se o DroidDeck está aberto nele.')),
        duration: const Duration(seconds: 3),
      ));
  }

  void _rotate(int ticks) {
    if (!widget.live || ticks == 0) return;
    ThemeController.instance.tapFeedback();
    _rotation.add(ticks);
  }

  void _touch(Offset at, {required bool hold}) {
    if (!widget.live) return;
    ThemeController.instance.tapFeedback();
    final sent = _service?.touchPlugin(
            widget.button.id,
            at.dx.round().clamp(0, dialCanvasWidth.toInt() - 1),
            at.dy.round().clamp(0, dialCanvasHeight.toInt() - 1),
            hold) ??
        false;
    if (!sent) _offline();
  }

  // ---- Apertar o dial (o mesmo caminho de segurar uma tecla de plugin) ----

  bool _press(int by) {
    if (_pressing != null) return false;
    ThemeController.instance.tapFeedback();
    if (!_hold.start(widget.button.id)) {
      // Sem o hub: vai como toque pelo caminho normal, que avisa se o PC não responder.
      widget.onTap();
      return false;
    }
    // Ir para o fundo (ou a janela perder o foco) solta: o aviso de soltar pode não vir.
    _lifecycle ??= AppLifecycleListener(onStateChange: (state) {
      if (state != AppLifecycleState.resumed) _release();
    });
    setState(() => _pressing = by);
    return true;
  }

  void _release({bool rebuild = true}) {
    _hold.stop();
    if (_pressing == null) return;
    _pressing = null;
    if (rebuild && mounted) setState(() {});
  }

  // ---- Teclado e roda do mouse ----

  KeyEventResult _onKey(FocusNode node, KeyEvent event) {
    if (_clicked) setState(() => _clicked = false);
    final key = event.logicalKey;
    final press = key == LogicalKeyboardKey.enter ||
        key == LogicalKeyboardKey.numpadEnter ||
        key == LogicalKeyboardKey.space;
    if (press) {
      if (event is KeyDownEvent) _press(-1);
      if (event is KeyUpEvent && _pressing == -1) _release();
      return KeyEventResult.handled;
    }
    final ticks = switch (key) {
      LogicalKeyboardKey.arrowUp || LogicalKeyboardKey.arrowRight => 1,
      LogicalKeyboardKey.arrowDown || LogicalKeyboardKey.arrowLeft => -1,
      LogicalKeyboardKey.pageUp => 5,
      LogicalKeyboardKey.pageDown => -5,
      _ => 0,
    };
    if (ticks != 0) {
      if (event is! KeyUpEvent) _rotate(ticks);
      return KeyEventResult.handled;
    }
    if (key == LogicalKeyboardKey.keyT) {
      if (event is KeyDownEvent) {
        _touch(const Offset(dialCanvasWidth / 2, dialCanvasHeight / 2),
            hold: HardwareKeyboard.instance.isShiftPressed);
      }
      return KeyEventResult.handled;
    }
    return KeyEventResult.ignored;
  }

  void _onSignal(PointerSignalEvent event) {
    if (event is! PointerScrollEvent) return;
    // Registrado: a página atrás não rola junto.
    GestureBinding.instance.pointerSignalResolver.register(event, (resolved) {
      _wheel -= (resolved as PointerScrollEvent).scrollDelta.dy;
      final ticks = _wheel ~/ 40;
      if (ticks == 0) return;
      _wheel = 0;
      // Um "clique" da roda vale um passo, seja qual for o tamanho do salto.
      _rotate(ticks.sign);
    });
  }

  // ---- Desenho ----

  @override
  Widget build(BuildContext context) => Watch(_build);

  Widget _build(BuildContext context) {
    final PluginLookStore? store = _service?.plugins;
    final button = widget.button;
    final look = store?.of(button.id).value['tap'];
    final disabled = store?.enabled.value == false;
    final status = pluginStatusOf(look, disabled);
    final face = ButtonLook(button: button, onTap: widget.onTap, onLongPress: widget.onLongPress);
    final screen = look?.dial;
    final title = face.ownLabel ?? look?.title ?? tr('Plugin (experimental)');

    final content = LayoutBuilder(builder: (context, c) {
      final width = c.maxWidth, height = c.maxHeight;
      // A tela é 2:1. Os controles vão embaixo ou ao lado: onde ela fica maior.
      final below = math.min(width, 2 * (height - PluginDialButton.controlRow));
      final beside = math.min(width - PluginDialButton.controlColumn, 2 * height);
      final wide = beside > below;
      final strip = Padding(
        padding: const EdgeInsets.all(2),
        child: FittedBox(
          child: ClipRRect(
            borderRadius: BorderRadius.circular(8),
            child: _strip(screen, look, face, title, status),
          ),
        ),
      );
      final controls = [
        _step(-1, Icons.remove, tr('Girar para a esquerda'), screen),
        _knob(screen),
        _step(1, Icons.add, tr('Girar para a direita'), screen),
      ];
      return wide
          ? Row(children: [
              Expanded(child: strip),
              SizedBox(
                width: PluginDialButton.controlColumn,
                // De cima para baixo: +, apertar, −.
                child: Column(
                    children: [for (final w in controls.reversed) Expanded(child: w)]),
              ),
            ])
          : Column(children: [
              Expanded(flex: 5, child: strip),
              ConstrainedBox(
                constraints: BoxConstraints(
                    minHeight: math.min(PluginDialButton.controlRow, height / 2),
                    maxHeight: math.max(math.min(PluginDialButton.controlRow, height / 2),
                        math.min(64, height - math.max(0, below) / 2))),
                child: Row(children: [for (final w in controls) Expanded(child: w)]),
              ),
            ]);
    });

    final tile = RepaintBoundary(
      child: DeckTile(
        color: face.color,
        onTap: widget.live ? null : widget.onTap,
        onLongPress: widget.live ? null : widget.onLongPress,
        child: widget.live ? content : IgnorePointer(child: content),
      ),
    );
    if (!widget.live) {
      return Semantics(
          button: true, label: tr('Dial: {title}', {'title': title}), child: tile);
    }

    final primary = Theme.of(context).colorScheme.primary;
    return Semantics(
      container: true,
      explicitChildNodes: true,
      label: [
        tr('Dial: {title}', {'title': title}),
        if (screen?.item('value')?.text case final value? when value.isNotEmpty) value,
        if (status != null) status.$2,
      ].join(', '),
      hint: screen?.triggers.rotate,
      onIncrease: () => _rotate(1),
      onDecrease: () => _rotate(-1),
      child: Focus(
        focusNode: _focus,
        onKeyEvent: _onKey,
        onFocusChange: (focused) {
          if (!focused && _pressing == -1) _release();
          if (!focused) _clicked = false;
          if (mounted) setState(() => _focused = focused);
        },
        child: Listener(
          onPointerSignal: _onSignal,
          onPointerDown: (_) {
            // Depois de um clique, o teclado vale para este dial.
            if (!_focus.hasFocus) {
              _clicked = true;
              _focus.requestFocus();
            }
          },
          child: DecoratedBox(
            position: DecorationPosition.foreground,
            decoration: BoxDecoration(
              borderRadius: BorderRadius.circular(8),
              border: _focused &&
                      !_clicked &&
                      FocusManager.instance.highlightMode == FocusHighlightMode.traditional
                  ? Border.all(color: primary, width: 2)
                  : null,
            ),
            child: tile,
          ),
        ),
      ),
    );
  }

  Widget _strip(PluginDialLook? screen, PluginLook? look, ButtonLook face, String title,
      (IconData, String)? status) {
    final Widget picture;
    if (screen != null && status == null) {
      picture = PluginDialStrip(
        look: screen,
        ownTitle: face.ownLabel,
        ownIcon: face.hasOwnIcon ? face.icon(size: 48) : null,
      );
    } else {
      // Plugin parado, com defeito ou indisponível: o nome e o porquê.
      picture = Container(
        width: dialCanvasWidth,
        height: dialCanvasHeight,
        color: Colors.black,
        padding: const EdgeInsets.all(6),
        child: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          children: [
            if (face.hasOwnIcon)
              IconTheme.merge(
                  data: const IconThemeData(color: Colors.white), child: face.icon(size: 30))
            else
              PluginImage(
                data: look?.image,
                size: 30,
                fallback: const Icon(Icons.extension_outlined, size: 30, color: Colors.white),
              ),
            const SizedBox(height: 2),
            Text(title,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                textScaler: TextScaler.noScaling,
                style: const TextStyle(
                    color: Colors.white, fontSize: 16, fontWeight: FontWeight.w600)),
            if (status != null)
              Padding(
                padding: const EdgeInsets.only(top: 3),
                child: PluginStatusBadge(status),
              ),
          ],
        ),
      );
    }
    final box = SizedBox(width: dialCanvasWidth, height: dialCanvasHeight, child: picture);
    if (!widget.live) return box;

    const center = Offset(dialCanvasWidth / 2, dialCanvasHeight / 2);
    final touch = screen?.triggers.touch, longTouch = screen?.triggers.longTouch;
    return Semantics(
      button: true,
      label: touch == null
          ? tr('Tocar na tela')
          : tr('Tocar na tela: {what}', {'what': touch}),
      onLongPressHint: longTouch ?? tr('Toque longo na tela'),
      onTap: () => _touch(center, hold: false),
      onLongPress: () => _touch(center, hold: true),
      excludeSemantics: true,
      child: GestureDetector(
        key: const ValueKey('dial-strip'),
        behavior: HitTestBehavior.opaque,
        excludeFromSemantics: true,
        onTapUp: (d) => _touch(d.localPosition, hold: false),
        onLongPressStart: (d) => _touch(d.localPosition, hold: true),
        // Só o eixo vertical: arrastar na horizontal continua trocando de perfil.
        onVerticalDragStart: (_) => _drag = 0,
        onVerticalDragUpdate: (d) {
          // Em pixels da tela, não do desenho, para o passo não depender do tamanho.
          _drag -= d.delta.dy;
          final ticks = _drag ~/ PluginDialButton.dragStep;
          if (ticks == 0) return;
          _drag -= ticks * PluginDialButton.dragStep;
          _rotate(ticks);
        },
        child: box,
      ),
    );
  }

  Widget _knob(PluginDialLook? screen) {
    final push = screen?.triggers.push;
    final label =
        push == null ? tr('Apertar o dial') : tr('Apertar o dial: {what}', {'what': push});
    return _DialControl(
      key: const ValueKey('dial-knob'),
      label: label,
      pressed: _pressing != null,
      round: true,
      icon: Icons.radio_button_checked,
      enabled: widget.live,
      // O leitor de tela não segura: ativar vale como um toque.
      onSemanticTap: widget.onTap,
      onDown: _press,
      onUp: (pointer) {
        if (_pressing == pointer) _release();
      },
      onCancel: (pointer) {
        if (_pressing == pointer) _release();
      },
    );
  }

  Widget _step(int ticks, IconData icon, String label, PluginDialLook? screen) {
    final rotate = screen?.triggers.rotate;
    return _RepeatControl(
      key: ValueKey(ticks > 0 ? 'dial-plus' : 'dial-minus'),
      icon: icon,
      label: rotate == null ? label : '$label ($rotate)',
      enabled: widget.live,
      onStep: () => _rotate(ticks),
    );
  }
}

/// A aparência de um controle do dial.
class _ControlFace extends StatelessWidget {
  final IconData icon;
  final bool pressed;
  final bool round;

  const _ControlFace({required this.icon, required this.pressed, this.round = false});

  @override
  Widget build(BuildContext context) {
    final fg = DeckTile.foregroundOf(context);
    return Padding(
      padding: const EdgeInsets.all(2),
      child: DecoratedBox(
        decoration: BoxDecoration(
          color: fg.withValues(alpha: pressed ? 0.35 : 0.12),
          borderRadius: BorderRadius.circular(round ? 999 : 8),
          border: Border.all(color: fg.withValues(alpha: round ? 0.5 : 0.2), width: round ? 2 : 1),
        ),
        child: Center(
          child: FittedBox(
            fit: BoxFit.scaleDown,
            child: Icon(icon, size: 22, color: fg),
          ),
        ),
      ),
    );
  }
}

/// O botão do meio: aperta quando o dedo encosta e solta quando sai. A espera curta deixa
/// o arrasto que troca de perfil começar em cima dele sem apertar.
class _DialControl extends StatefulWidget {
  final IconData icon;
  final String label;
  final bool pressed;
  final bool round;
  final bool enabled;
  final VoidCallback onSemanticTap;
  final bool Function(int pointer) onDown;
  final ValueChanged<int> onUp;
  final ValueChanged<int> onCancel;

  const _DialControl({
    super.key,
    required this.icon,
    required this.label,
    required this.pressed,
    required this.round,
    required this.enabled,
    required this.onSemanticTap,
    required this.onDown,
    required this.onUp,
    required this.onCancel,
  });

  /// Como nas teclas de plugin: um dedo que arrasta antes disto não aperta.
  static const delay = Duration(milliseconds: 80);

  @override
  State<_DialControl> createState() => _DialControlState();
}

class _DialControlState extends State<_DialControl> {
  Timer? _arm;
  int? _pointer;
  Offset _origin = Offset.zero;

  @override
  void dispose() {
    _arm?.cancel();
    super.dispose();
  }

  void _down(PointerDownEvent e) {
    if (_pointer != null || e.buttons & 1 == 0) return;
    _pointer = e.pointer;
    _origin = e.position;
    _arm = Timer(_DialControl.delay, () {
      _arm = null;
      widget.onDown(e.pointer);
    });
  }

  void _move(PointerMoveEvent e) {
    if (_pointer == e.pointer && _arm != null && (e.position - _origin).distance > kTouchSlop) {
      _arm!.cancel();
      _arm = null;
      _pointer = null;
    }
  }

  void _up(PointerUpEvent e) {
    if (_pointer != e.pointer) return;
    _pointer = null;
    // Toque mais curto que a espera: aperta e solta agora.
    if (_arm != null) {
      _arm!.cancel();
      _arm = null;
      widget.onDown(e.pointer);
    }
    widget.onUp(e.pointer);
  }

  void _cancel(PointerCancelEvent e) {
    if (_pointer != e.pointer) return;
    _pointer = null;
    _arm?.cancel();
    _arm = null;
    widget.onCancel(e.pointer);
  }

  @override
  Widget build(BuildContext context) {
    final face = _ControlFace(icon: widget.icon, pressed: widget.pressed, round: widget.round);
    if (!widget.enabled) return face;
    return Semantics(
      button: true,
      label: widget.label,
      onTap: widget.onSemanticTap,
      excludeSemantics: true,
      child: Tooltip(
        message: widget.label,
        // Só no mouse: no toque, segurar é o gesto do próprio botão.
        triggerMode: TooltipTriggerMode.manual,
        excludeFromSemantics: true,
        child: Listener(
          behavior: HitTestBehavior.opaque,
          onPointerDown: _down,
          onPointerMove: _move,
          onPointerUp: _up,
          onPointerCancel: _cancel,
          child: face,
        ),
      ),
    );
  }
}

/// − e +: um passo ao soltar; segurando, um atrás do outro. Arrastar não gira.
class _RepeatControl extends StatefulWidget {
  final IconData icon;
  final String label;
  final bool enabled;
  final VoidCallback onStep;

  const _RepeatControl({
    super.key,
    required this.icon,
    required this.label,
    required this.enabled,
    required this.onStep,
  });

  static const repeatAfter = Duration(milliseconds: 400);
  static const repeatEvery = Duration(milliseconds: 100);

  @override
  State<_RepeatControl> createState() => _RepeatControlState();
}

class _RepeatControlState extends State<_RepeatControl> {
  Timer? _timer;
  int? _pointer;
  Offset _origin = Offset.zero;
  bool _repeated = false;
  AppLifecycleListener? _lifecycle;

  @override
  void dispose() {
    _lifecycle?.dispose();
    _timer?.cancel();
    super.dispose();
  }

  void _stop() {
    _timer?.cancel();
    _timer = null;
    if (_pointer == null) return;
    _pointer = null;
    if (mounted) setState(() {});
  }

  void _down(PointerDownEvent e) {
    if (_pointer != null || e.buttons & 1 == 0) return;
    _origin = e.position;
    _repeated = false;
    setState(() => _pointer = e.pointer);
    _timer = Timer(_RepeatControl.repeatAfter, () {
      _repeated = true;
      widget.onStep();
      _timer = Timer.periodic(_RepeatControl.repeatEvery, (_) => widget.onStep());
    });
    // Sem o aviso de soltar (app no fundo), a repetição não pode continuar.
    _lifecycle ??= AppLifecycleListener(onStateChange: (state) {
      if (state != AppLifecycleState.resumed) _stop();
    });
  }

  @override
  Widget build(BuildContext context) {
    final face = _ControlFace(icon: widget.icon, pressed: _pointer != null);
    if (!widget.enabled) return face;
    return Semantics(
      button: true,
      label: widget.label,
      onTap: widget.onStep,
      excludeSemantics: true,
      child: Tooltip(
        message: widget.label,
        triggerMode: TooltipTriggerMode.manual,
        excludeFromSemantics: true,
        child: Listener(
          behavior: HitTestBehavior.opaque,
          onPointerDown: _down,
          onPointerMove: (e) {
            // Antes de repetir, um dedo que anda está trocando de perfil.
            if (_pointer == e.pointer && !_repeated &&
                (e.position - _origin).distance > kTouchSlop) {
              _stop();
            }
          },
          onPointerUp: (e) {
            if (_pointer != e.pointer) return;
            if (!_repeated) widget.onStep();
            _stop();
          },
          onPointerCancel: (e) {
            if (_pointer == e.pointer) _stop();
          },
          child: face,
        ),
      ),
    );
  }
}
