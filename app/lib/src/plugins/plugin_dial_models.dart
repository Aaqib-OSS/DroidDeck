/// A tela de um dial de plugin como o PC a manda (já conferida lá): itens numa área de
/// 200 x 100, como a fatia da tela de toque do Stream Deck +. Ainda assim o app confere os
/// limites de novo antes de desenhar.
library;

import 'package:droiddeck/core/core.dart';
import 'package:flutter/foundation.dart';

import 'plugin_models.dart';

/// Parâmetro da ação que faz do botão um dial.
const pluginControllerParameter = 'controller';
const pluginEncoderController = 'Encoder';

const dialCanvasWidth = 200.0;
const dialCanvasHeight = 100.0;
const _maxItems = 24;
const _maxText = 256;

/// O botão é um dial? Só a ação do toque vale: apertar, girar e tocar são dela.
bool isDialButton(DeckButton button) =>
    isPluginAction(button.action) && isDialAction(button.action);

bool isDialAction(DeckAction? action) =>
    action?.parameters[pluginControllerParameter]?.toLowerCase() ==
    pluginEncoderController.toLowerCase();

double? _number(Object? value) => value is num && value.isFinite ? value.toDouble() : null;

int? _whole(Object? value, int min, int max) =>
    _number(value)?.clamp(min, max).toInt();

String? _string(Object? value, [int max = 400]) {
  if (value is! String || value.isEmpty) return null;
  return value.length > max ? value.substring(0, max) : value;
}

class PluginDialItem {
  final String key;

  /// 'text', 'pixmap', 'bar' ou 'gbar'.
  final String type;
  final int x, y, width, height;
  final double opacity;

  /// Cor "#rrggbb", "transparent" ou degradê "0:#rrggbb,1:#rrggbb".
  final String? background;
  final String? text;
  final String? color;
  final String? alignment;
  final int? fontSize;
  final int? fontWeight;
  final String? overflow;

  /// Data URI. Conteúdo de terceiros: só é desenhado.
  final String? image;
  final double value, min, max;
  final int subtype;
  final int borderWidth;
  final int barHeight;
  final String? barBackground;
  final String? barFill;
  final String? barBorder;

  const PluginDialItem({
    required this.key,
    required this.type,
    required this.x,
    required this.y,
    required this.width,
    required this.height,
    this.opacity = 1,
    this.background,
    this.text,
    this.color,
    this.alignment,
    this.fontSize,
    this.fontWeight,
    this.overflow,
    this.image,
    this.value = 0,
    this.min = 0,
    this.max = 100,
    this.subtype = 4,
    this.borderWidth = 2,
    this.barHeight = 10,
    this.barBackground,
    this.barFill,
    this.barBorder,
  });

  /// Quanto da barra está cheio, de 0 a 1.
  double get fraction => max > min ? ((value - min) / (max - min)).clamp(0.0, 1.0) : 0;

  /// Null para um item que não cabe na área ou de tipo que este app não conhece.
  static PluginDialItem? fromJson(Object? json) {
    if (json is! Map) return null;
    final key = _string(json['key'], 64), type = json['type'];
    final x = _number(json['x']), y = _number(json['y']);
    final w = _number(json['width']), h = _number(json['height']);
    if (key == null ||
        !const {'text', 'pixmap', 'bar', 'gbar'}.contains(type) ||
        x == null || y == null || w == null || h == null ||
        x < 0 || y < 0 || w < 1 || h < 1 ||
        x + w > dialCanvasWidth || y + h > dialCanvasHeight) {
      return null;
    }
    final min = _number(json['min']) ?? 0, max = _number(json['max']) ?? 100;
    final text = json['text'];
    final image = json['image'];
    return PluginDialItem(
      key: key,
      type: type as String,
      x: x.toInt(),
      y: y.toInt(),
      width: w.toInt(),
      height: h.toInt(),
      opacity: (_number(json['opacity']) ?? 1).clamp(0.0, 1.0),
      background: _string(json['background']),
      text: text is String
          ? (text.length > _maxText ? text.substring(0, _maxText) : text)
          : null,
      color: _string(json['color']),
      alignment: _string(json['alignment']),
      fontSize: _whole(json['fontSize'], 1, 100),
      fontWeight: _whole(json['fontWeight'], 100, 1000),
      overflow: _string(json['overflow']),
      image: image is String && image.isNotEmpty ? image : null,
      value: _number(json['value']) ?? min,
      min: min,
      max: max,
      subtype: _whole(json['subtype'], 0, 4) ?? 4,
      borderWidth: _whole(json['borderWidth'], 0, 20) ?? 2,
      barHeight: _whole(json['barHeight'], 1, 100) ?? 10,
      barBackground: _string(json['barBackground']),
      barFill: _string(json['barFill']),
      barBorder: _string(json['barBorder']),
    );
  }

  List<Object?> get _fields => [
        key, type, x, y, width, height, opacity, background, text, color, alignment,
        fontSize, fontWeight, overflow, image, value, min, max, subtype, borderWidth,
        barHeight, barBackground, barFill, barBorder,
      ];

  @override
  bool operator ==(Object other) =>
      other is PluginDialItem && listEquals(other._fields, _fields);

  @override
  int get hashCode => Object.hashAll(_fields);
}

/// O que cada gesto faz, nas palavras do plugin.
class PluginDialTriggers {
  final String? rotate, push, touch, longTouch;

  const PluginDialTriggers({this.rotate, this.push, this.touch, this.longTouch});

  @override
  bool operator ==(Object other) =>
      other is PluginDialTriggers &&
      other.rotate == rotate &&
      other.push == push &&
      other.touch == touch &&
      other.longTouch == longTouch;

  @override
  int get hashCode => Object.hash(rotate, push, touch, longTouch);
}

class PluginDialLook {
  /// De baixo para cima.
  final List<PluginDialItem> items;

  /// Data URI do fundo, atrás dos itens.
  final String? background;
  final PluginDialTriggers triggers;

  const PluginDialLook({
    this.items = const [],
    this.background,
    this.triggers = const PluginDialTriggers(),
  });

  PluginDialItem? item(String key) => items.where((i) => i.key == key).firstOrNull;

  static PluginDialLook? fromJson(Object? json) {
    if (json is! Map) return null;
    final items = json['items'], t = json['triggers'];
    return PluginDialLook(
      items: [
        if (items is List)
          for (final i in items.take(_maxItems))
            if (PluginDialItem.fromJson(i) case final item?) item,
      ],
      background: _string(json['background'], 1 << 22),
      triggers: t is Map
          ? PluginDialTriggers(
              rotate: _string(t['rotate'], 100),
              push: _string(t['push'], 100),
              touch: _string(t['touch'], 100),
              longTouch: _string(t['longTouch'], 100),
            )
          : const PluginDialTriggers(),
    );
  }

  @override
  bool operator ==(Object other) =>
      other is PluginDialLook &&
      other.background == background &&
      other.triggers == triggers &&
      listEquals(other.items, items);

  @override
  int get hashCode => Object.hash(background, triggers, Object.hashAll(items));
}
