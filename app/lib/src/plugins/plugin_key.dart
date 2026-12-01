import 'dart:async';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:flutter/material.dart';

import '../stream_deck/buttons/button_look.dart';
import '../stream_deck/buttons/colors.dart';
import 'plugin_image.dart';
import 'plugin_look_store.dart';
import 'plugin_models.dart';

/// O visual das teclas de plugin guardado pelo serviço de tempo real; null sem ele
/// (prévias fora do app montado).
PluginLookStore? _store() {
  try {
    return Injector.get<SignalRService>().plugins;
  } catch (_) {
    return null;
  }
}

/// A cara de um botão de plugin: imagem, título e estado que o plugin manda ao vivo.
///
/// - O rótulo do usuário vale mais que o título do plugin, e o ícone ou imagem que o
///   usuário escolheu vale mais que a imagem do plugin.
/// - A imagem do plugin é feita para a tecla inteira: ocupa o botão todo.
/// - Plugin que não está rodando é dito com ícone e palavra, não só apagando.
///
/// Lê o signal só deste botão: as mudanças de um não redesenham os outros.
class PluginKeyFace extends StatelessWidget {
  final ButtonLook look;

  /// 'tap' ou 'active' (ver [pluginFaceSlot]).
  final String slot;

  const PluginKeyFace({super.key, required this.look, required this.slot});

  @override
  Widget build(BuildContext context) => Watch(_face);

  Widget _face(BuildContext context) {
    final store = _store();
    final button = look.button;
    final on = look.toggledOn;
    final looks = store?.of(button.id).value ?? const <String, PluginLook>{};
    // Ligado e sem visual próprio do estado ligado: fica o do toque.
    final plugin = looks[slot] ?? looks['tap'];
    final disabled = store?.enabled.value == false;

    final ownTitle =
        on && (button.activeLabel?.isNotEmpty ?? false) ? button.activeLabel : look.ownLabel;
    final title = ownTitle ?? ((plugin?.showTitle ?? false) ? plugin?.title : null);
    final ownIcon = look.hasOwnIcon ||
        (on &&
            ((button.activeIconBase64?.isNotEmpty ?? false) ||
                (button.activeIconName?.isNotEmpty ?? false)));
    final status = pluginStatusOf(plugin, disabled);

    final Widget face;
    if (!ownIcon && plugin?.image != null) {
      face = Semantics(
        toggled: button.toggle ? on : null,
        child: DeckTile(
          color: look.color,
          active: on,
          activeColor: look.activeColor,
          onTap: look.onTap,
          onLongPress: look.onLongPress,
          bleed: true,
          child: _FullKey(look: plugin!, title: title, status: status),
        ),
      );
    } else {
      final tile = look.tile(
        active: false,
        // Sem ícone do usuário o selo de status ocupa o lugar do ícone genérico, sem
        // cobrir nada.
        icon: ownIcon
            ? look.icon()
            : (status != null
                ? PluginStatusBadge(status)
                : const Icon(Icons.extension_outlined)),
        label: title,
      );
      face = status == null || !ownIcon
          ? tile
          : Stack(
              fit: StackFit.expand,
              children: [
                tile,
                Positioned(
                  top: 3,
                  left: 3,
                  right: 3,
                  child: IgnorePointer(child: Center(child: PluginStatusBadge(status))),
                ),
              ],
            );
    }
    // Tecla sem texto nenhum ainda precisa de nome no leitor de tela.
    return RepaintBoundary(
      child: title == null
          ? Semantics(label: tr('Plugin (experimental)'), child: face)
          : face,
    );
  }

}

/// Por que a tecla (ou o dial) não está funcionando, em ícone e palavra; null se está.
(IconData, String)? pluginStatusOf(PluginLook? look, bool disabled) {
  // Sem conexão o selo de conexão já avisa; aqui só o que é do plugin.
  if (disabled) return (Icons.extension_off, tr('Plugins desligados'));
  return switch (look?.status) {
    null || PluginKeyStatus.running => null,
    PluginKeyStatus.starting => (Icons.hourglass_top, tr('Iniciando')),
    PluginKeyStatus.stopped => (Icons.pause_circle_outline, tr('Parado')),
    PluginKeyStatus.failed => (Icons.error_outline, tr('Falhou')),
    PluginKeyStatus.unavailable => (Icons.extension_off, tr('Indisponível')),
  };
}

/// Imagem do plugin na tecla inteira, com o título por cima.
class _FullKey extends StatelessWidget {
  final PluginLook look;
  final String? title;
  final (IconData, String)? status;

  const _FullKey({required this.look, required this.title, required this.status});

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(builder: (context, c) {
      final side = c.maxWidth < c.maxHeight ? c.maxWidth : c.maxHeight;
      final edge = (side * 0.05).clamp(2.0, 6.0);
      // Na Moldura o canto inferior direito é chanfrado: o título de baixo sobe e
      // estreita para não perder letras no corte.
      final chamfered = look.titleAlignment == PluginTitleAlignment.bottom &&
          DeckTheme.of(context).tileStyle == DeckTileStyle.frame;
      final inset = chamfered
          ? EdgeInsets.fromLTRB(side * 0.11, edge, side * 0.11, side * 0.15)
          : EdgeInsets.all(edge);
      return Stack(
        fit: StackFit.expand,
        children: [
          Opacity(
            opacity: status == null ? 1 : 0.35,
            child: PluginImage(
              data: look.image,
              fallback: Icon(Icons.broken_image_outlined,
                  size: (side * 0.36).clamp(16.0, 48.0),
                  color: DeckTile.foregroundOf(context)),
            ),
          ),
          if (title != null && title!.isNotEmpty)
            Padding(
              padding: inset,
              child: Align(
                alignment: switch (look.titleAlignment) {
                  PluginTitleAlignment.top => Alignment.topCenter,
                  PluginTitleAlignment.middle => Alignment.center,
                  PluginTitleAlignment.bottom => Alignment.bottomCenter,
                },
                child: _title(context, title!, side, c.maxWidth - inset.horizontal),
              ),
            ),
          if (status != null)
            // No lado oposto ao título; com o título no meio, em cima.
            Align(
              alignment: look.titleAlignment == PluginTitleAlignment.top
                  ? Alignment.bottomCenter
                  : (look.titleAlignment == PluginTitleAlignment.bottom
                      ? Alignment.center
                      : Alignment.topCenter),
              child: Padding(
                padding: const EdgeInsets.all(3),
                child: PluginStatusBadge(status!),
              ),
            ),
        ],
      );
    });
  }

  Widget _title(BuildContext context, String text, double side, double width) {
    final color = parseHexColor(look.titleColor) ?? Colors.white;
    final proportional = (side * 0.13).clamp(10.0, 16.0);
    // O tamanho do manifest é para uma tecla de 72 px; nunca abaixo de 10 aqui.
    final preferred = look.fontSize == null
        ? proportional
        : (look.fontSize! * side / 72).clamp(10.0, (side * 0.24).clamp(10.0, 28.0));
    // Contorno para ler por cima de qualquer imagem.
    final halo = color.computeLuminance() < 0.3 ? Colors.white : Colors.black;
    return Text(
      text,
      textAlign: TextAlign.center,
      maxLines: 3,
      overflow: TextOverflow.ellipsis,
      style: TextStyle(
        color: color,
        fontSize: fitWordsFontSize(text, preferred, width, MediaQuery.textScalerOf(context)),
        fontWeight: FontWeight.w600,
        height: 1.15,
        shadows: [
          Shadow(color: halo, blurRadius: 3),
          Shadow(color: halo.withValues(alpha: 0.8), blurRadius: 6),
        ],
      ),
    );
  }
}

/// "Falhou", "Parado"...: ícone e palavra num selo escuro, legível sobre qualquer tecla.
class PluginStatusBadge extends StatelessWidget {
  final (IconData, String) status;

  const PluginStatusBadge(this.status, {super.key});

  @override
  Widget build(BuildContext context) => FittedBox(
        fit: BoxFit.scaleDown,
        child: Container(
          padding: const EdgeInsets.symmetric(horizontal: 5, vertical: 2),
          decoration: BoxDecoration(
            color: const Color(0xE6111111),
            borderRadius: BorderRadius.circular(999),
          ),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(status.$1, size: 11, color: const Color(0xFFFBBF24)),
              const SizedBox(width: 3),
              Text(status.$2,
                  style: const TextStyle(
                      fontSize: 10, fontWeight: FontWeight.w600, color: Color(0xFFF4F4F5))),
            ],
          ),
        ),
      );
}

/// showOk / showAlert de um plugin: um sinal curto por cima da tecla, de qualquer gesto.
class PluginFeedbackOverlay extends StatefulWidget {
  final String buttonId;
  final Widget child;

  const PluginFeedbackOverlay({super.key, required this.buttonId, required this.child});

  static const duration = Duration(milliseconds: 1100);

  @override
  State<PluginFeedbackOverlay> createState() => _PluginFeedbackOverlayState();
}

class _PluginFeedbackOverlayState extends State<PluginFeedbackOverlay> {
  StreamSubscription<PluginFeedback>? _subscription;
  Timer? _hide;
  bool? _ok;

  @override
  void initState() {
    super.initState();
    _subscribe();
  }

  @override
  void didUpdateWidget(PluginFeedbackOverlay old) {
    super.didUpdateWidget(old);
    if (old.buttonId == widget.buttonId) return;
    _subscription?.cancel();
    _hide?.cancel();
    _ok = null;
    _subscribe();
  }

  void _subscribe() {
    _subscription = _store()
        ?.feedback
        .where((f) => f.buttonId == widget.buttonId)
        .listen((f) {
      if (!mounted) return;
      _hide?.cancel();
      _hide = Timer(PluginFeedbackOverlay.duration, () {
        if (mounted) setState(() => _ok = null);
      });
      setState(() => _ok = f.ok);
    });
  }

  @override
  void dispose() {
    _subscription?.cancel();
    _hide?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    return Stack(
      fit: StackFit.passthrough,
      children: [
        widget.child,
        Positioned.fill(
          child: IgnorePointer(
            child: AnimatedSwitcher(
              duration: Duration(milliseconds: reduce ? 0 : 160),
              child: _ok == null ? const SizedBox.shrink() : _sign(_ok!),
            ),
          ),
        ),
      ],
    );
  }

  Widget _sign(bool ok) => Semantics(
        key: ValueKey(ok ? 'plugin-ok' : 'plugin-alert'),
        liveRegion: true,
        label: ok ? tr('Feito') : tr('O plugin avisou um problema'),
        child: Center(
          child: FractionallySizedBox(
            widthFactor: 0.6,
            heightFactor: 0.6,
            child: FittedBox(
              child: Container(
                padding: const EdgeInsets.all(5),
                decoration: const BoxDecoration(color: Color(0xE6111111), shape: BoxShape.circle),
                child: Icon(
                  ok ? Icons.check_circle : Icons.warning_rounded,
                  size: 32,
                  color: ok ? const Color(0xFF4ADE80) : const Color(0xFFFBBF24),
                ),
              ),
            ),
          ),
        ),
      );
}
