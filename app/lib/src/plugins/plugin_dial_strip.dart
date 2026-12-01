import 'dart:math' as math;

import 'package:flutter/material.dart';

import 'plugin_dial_models.dart';
import 'plugin_image.dart';

/// Cor "#rrggbb" ou "transparent", como o PC manda.
Color? dialColor(String? value) {
  if (value == 'transparent') return const Color(0x00000000);
  if (value == null || value.length != 7 || value[0] != '#') return null;
  final n = int.tryParse(value.substring(1), radix: 16);
  return n == null ? null : Color(0xFF000000 | n);
}

/// Cor ou degradê da esquerda para a direita ("0:#ff0000,1:#00ff00"). Null se não der
/// para ler.
({Color? color, Gradient? gradient})? dialPaint(String? value) {
  if (value == null) return null;
  if (!value.contains(':')) {
    final color = dialColor(value);
    return color == null ? null : (color: color, gradient: null);
  }
  final colors = <Color>[];
  final stops = <double>[];
  for (final part in value.split(',')) {
    final pair = part.split(':');
    final stop = pair.length == 2 ? double.tryParse(pair[0]) : null;
    final color = pair.length == 2 ? dialColor(pair[1]) : null;
    if (stop == null || color == null) return null;
    stops.add(stop.clamp(0.0, 1.0));
    colors.add(color);
  }
  if (colors.length == 1) return (color: colors.first, gradient: null);
  return (color: null, gradient: LinearGradient(colors: colors, stops: stops));
}

/// A fatia de 200 x 100 da tela de toque de um dial, desenhada nas coordenadas dela (quem
/// usa a escala). Fundo preto, como a tela do aparelho.
class PluginDialStrip extends StatelessWidget {
  final PluginDialLook look;

  /// O rótulo do usuário no lugar do título do plugin.
  final String? ownTitle;

  /// O ícone do usuário no lugar do item "icon".
  final Widget? ownIcon;

  const PluginDialStrip({super.key, required this.look, this.ownTitle, this.ownIcon});

  @override
  Widget build(BuildContext context) {
    // Posições e fontes são em pixels do desenho: o tamanho de texto do aparelho não vale
    // aqui (a escala do botão inteiro já vale).
    return MediaQuery.withNoTextScaling(
      child: SizedBox(
        width: dialCanvasWidth,
        height: dialCanvasHeight,
        child: ClipRect(
          child: Stack(
            children: [
              const Positioned.fill(child: ColoredBox(color: Colors.black)),
              if (look.background != null)
                Positioned.fill(
                  child: PluginImage(
                      data: look.background, fit: BoxFit.cover, fallback: const SizedBox()),
                ),
              for (final item in look.items)
                Positioned(
                  left: item.x.toDouble(),
                  top: item.y.toDouble(),
                  width: item.width.toDouble(),
                  height: item.height.toDouble(),
                  child: _item(item),
                ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _item(PluginDialItem item) {
    Widget content = switch (item.type) {
      'text' => _text(item),
      'pixmap' => _picture(item),
      _ => CustomPaint(painter: _BarPainter(item), size: Size.infinite),
    };
    final paint = dialPaint(item.background);
    if (paint != null) {
      content = DecoratedBox(
        decoration: BoxDecoration(color: paint.color, gradient: paint.gradient),
        child: content,
      );
    }
    return item.opacity >= 1 ? content : Opacity(opacity: item.opacity, child: content);
  }

  Widget _picture(PluginDialItem item) {
    if (item.key == 'icon' && ownIcon != null) {
      return FittedBox(child: ownIcon);
    }
    if (item.image == null) return const SizedBox.shrink();
    return PluginImage(
      data: item.image,
      fallback: const Icon(Icons.broken_image_outlined, size: 16, color: Colors.white54),
    );
  }

  Widget _text(PluginDialItem item) {
    final isTitle = item.key == 'title';
    final text = (isTitle ? ownTitle : null) ?? item.text ?? '';
    final size = (item.fontSize ?? 16).toDouble();
    final lines = math.max(1, item.height ~/ (size * 1.2));
    final align = switch (item.alignment) {
      'left' => TextAlign.left,
      'right' => TextAlign.right,
      _ => TextAlign.center,
    };
    final weight = FontWeight.values[((item.fontWeight ?? 400) / 100).round().clamp(1, 9) - 1];
    return ClipRect(
      child: Align(
        alignment: switch (align) {
          TextAlign.left => Alignment.centerLeft,
          TextAlign.right => Alignment.centerRight,
          _ => Alignment.center,
        },
        child: Text(
          text,
          textAlign: align,
          maxLines: lines,
          softWrap: lines > 1,
          overflow: switch (item.overflow) {
            'clip' => TextOverflow.clip,
            'fade' => TextOverflow.fade,
            _ => TextOverflow.ellipsis,
          },
          style: TextStyle(
            color: dialColor(item.color) ?? Colors.white,
            fontSize: size,
            fontWeight: weight,
            height: 1.15,
          ),
        ),
      ),
    );
  }
}

/// Os itens "bar" (enchimento) e "gbar" (trilho com um indicador triangular embaixo).
/// Subtipos: 0 retângulo, 1 retângulo a partir do meio, 2 trapézio, 3 dois trapézios a
/// partir do meio, 4 canaleta arredondada.
class _BarPainter extends CustomPainter {
  final PluginDialItem item;

  _BarPainter(this.item);

  static const _darkGray = Color(0xFFA9A9A9);

  Paint _paintOf(String? value, Color fallback, Rect area) {
    final spec = dialPaint(value);
    final paint = Paint();
    if (spec?.gradient case final gradient?) {
      paint.shader = gradient.createShader(area);
    } else {
      paint.color = spec?.color ?? fallback;
    }
    return paint;
  }

  Path _shape(Rect r) {
    switch (item.subtype) {
      case 2:
        // Cresce da esquerda para a direita.
        return Path()
          ..moveTo(r.left, r.bottom - r.height * 0.25)
          ..lineTo(r.right, r.top)
          ..lineTo(r.right, r.bottom)
          ..lineTo(r.left, r.bottom)
          ..close();
      case 3:
        return Path()
          ..moveTo(r.left, r.top)
          ..lineTo(r.center.dx, r.center.dy - r.height * 0.12)
          ..lineTo(r.right, r.top)
          ..lineTo(r.right, r.bottom)
          ..lineTo(r.center.dx, r.center.dy + r.height * 0.12)
          ..lineTo(r.left, r.bottom)
          ..close();
      case 4:
        return Path()..addRRect(RRect.fromRectAndRadius(r, Radius.circular(r.height / 2)));
      default:
        return Path()..addRect(r);
    }
  }

  @override
  void paint(Canvas canvas, Size size) {
    final gradientBar = item.type == 'gbar';
    final track = gradientBar
        ? Rect.fromLTWH(0, 0, size.width, math.min(item.barHeight.toDouble(), size.height))
        : Offset.zero & size;
    final shape = _shape(track);
    canvas.drawPath(shape, _paintOf(item.barBackground, _darkGray, track));

    final at = track.left + track.width * item.fraction;
    if (!gradientBar) {
      final fromMiddle = item.subtype == 1 || item.subtype == 3;
      final filled = fromMiddle
          ? Rect.fromLTRB(math.min(at, track.center.dx), track.top,
              math.max(at, track.center.dx), track.bottom)
          : Rect.fromLTRB(track.left, track.top, at, track.bottom);
      canvas.save();
      canvas.clipPath(shape);
      canvas.drawRect(filled, _paintOf(item.barFill, Colors.white, track));
      canvas.restore();
    }

    if (item.borderWidth > 0) {
      canvas.drawPath(
        shape,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = item.borderWidth.toDouble()
          ..color = dialColor(item.barBorder) ?? Colors.white,
      );
    }

    if (gradientBar) {
      final room = math.max(4.0, size.height - track.bottom);
      final half = math.min(6.0, room);
      final top = math.min(track.bottom, size.height - room);
      canvas.drawPath(
        Path()
          ..moveTo(at, top)
          ..lineTo(at + half, top + room)
          ..lineTo(at - half, top + room)
          ..close(),
        _paintOf(item.barFill, Colors.white, track),
      );
    }
  }

  @override
  bool shouldRepaint(_BarPainter old) => old.item != item;
}
