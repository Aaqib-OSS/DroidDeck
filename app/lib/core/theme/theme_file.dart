import 'dart:convert';

import 'package:flutter/material.dart';

import 'app_theme.dart';
import 'deck_theme.dart';

/// Arquivo de tema (JSON): o formato que o PC valida e guarda (Services/ThemeService.cs)
/// e que o aparelho usa para guardar o tema escolhido.
const kThemeFormat = 1;
const kThemeNameMax = 40;
const kThemeIdMax = 64;

final _idPattern = RegExp(r'^[a-z0-9][a-z0-9_-]*$');
final _reservedDevice = RegExp(r'^(con|prn|aux|nul|com\d|lpt\d)$');
final _colorPattern = RegExp(r'^#[0-9a-fA-F]{6}$');
final _controlChars = RegExp(r'[\x00-\x1F\x7F-\x9F]');

bool _isReservedThemeId(String id) =>
    _reservedDevice.hasMatch(id) || kThemePresets.any((p) => p.id == id);

bool isValidThemeId(String id) =>
    id.length <= kThemeIdMax && _idPattern.hasMatch(id) && !_isReservedThemeId(id);

/// Lê um tema instalado. Campos desconhecidos são ignorados; lança [FormatException]
/// no que não der para usar. As mensagens são para o log: quem explica ao usuário o erro
/// de um arquivo importado é o PC.
ThemePreset themeFromJson(Object? json) {
  if (json is! Map) throw const FormatException('theme: not an object');
  final format = json['format'];
  if (format is! int || format < 1 || format > kThemeFormat) {
    throw FormatException('theme: unsupported format $format');
  }
  final id = json['id'];
  if (id is! String || !isValidThemeId(id)) {
    throw FormatException('theme: bad id $id');
  }
  final rawName = json['name'];
  final name = rawName is String ? rawName.trim() : '';
  if (name.isEmpty || name.length > kThemeNameMax || _controlChars.hasMatch(name)) {
    throw const FormatException('theme: bad name');
  }
  final colors = json['colors'];
  if (colors is! Map) throw const FormatException('theme: missing colors');
  final style = DeckTileStyle.values.asNameMap()[json['tileStyle']];
  if (style == null) throw const FormatException('theme: bad tileStyle');

  Color? optional(String field) {
    final value = colors[field];
    if (value == null) return null;
    if (value is! String || !_colorPattern.hasMatch(value)) {
      throw FormatException('theme: bad color $field');
    }
    return Color(0xFF000000 | int.parse(value.substring(1), radix: 16));
  }

  Color required(String field) =>
      optional(field) ?? (throw FormatException('theme: missing color $field'));

  return ThemePreset(
    id: id,
    name: name,
    accent: required('accent'),
    background: required('background'),
    surface: required('surface'),
    tile: required('tile'),
    outline: required('outline'),
    activeColor: optional('active'),
    foreground: optional('foreground'),
    tileStyle: style,
    installed: true,
  );
}

String _hex(Color c) =>
    '#${(c.toARGB32() & 0xFFFFFF).toRadixString(16).padLeft(6, '0').toUpperCase()}';

Map<String, dynamic> themeToJson(ThemePreset t) => {
      'format': kThemeFormat,
      'id': t.id,
      'name': t.ptName,
      'colors': {
        'accent': _hex(t.accent),
        'background': _hex(t.background),
        'surface': _hex(t.surface),
        'tile': _hex(t.tile),
        'outline': _hex(t.outline),
        if (t.activeColor != null) 'active': _hex(t.activeColor!),
        if (t.foreground != null) 'foreground': _hex(t.foreground!),
      },
      'tileStyle': t.tileStyle.name,
    };

/// Texto do arquivo exportado, indentado para quem quiser editar à mão.
String encodeThemeFile(ThemePreset t) =>
    const JsonEncoder.withIndent('  ').convert(themeToJson(t));

/// O visual atual (tema escolhido mais o destaque e o estilo trocados) como um tema
/// novo. Um tema instalado exportado com o mesmo nome mantém o id: importar de volta o
/// atualiza.
ThemePreset themeFromLook(ThemeSettings s, String name) {
  final base = s.preset;
  var trimmed = name.replaceAll(_controlChars, ' ').trim();
  if (trimmed.length > kThemeNameMax) {
    trimmed = trimmed.substring(0, kThemeNameMax).trim();
  }
  return ThemePreset(
    id: base.installed && trimmed == base.ptName ? base.id : themeIdFromName(trimmed),
    name: trimmed,
    accent: s.effectiveAccent,
    background: base.background,
    surface: base.surface,
    tile: base.tile,
    outline: base.outline,
    activeColor: base.activeColor,
    foreground: base.foreground,
    tileStyle: s.effectiveTileStyle,
    installed: true,
  );
}

/// Id seguro a partir do nome: "Âmbar escuro" vira "ambar-escuro". Nome sem letra
/// latina (em híndi, por exemplo) ganha um id pela hora.
String themeIdFromName(String name) {
  const accented = 'áàâãäåéèêëíìîïóòôõöúùûüçñ';
  const plain = 'aaaaaaeeeeiiiiooooouuuucn';
  var slug = name.toLowerCase().split('').map((c) {
    final i = accented.indexOf(c);
    return i < 0 ? c : plain[i];
  }).join();
  slug = slug.replaceAll(RegExp(r'[^a-z0-9]+'), '-').replaceAll(RegExp(r'^-+|-+$'), '');
  // Sobra espaço para o sufixo dos ids reservados.
  if (slug.length > kThemeIdMax - 7) slug = slug.substring(0, kThemeIdMax - 7);
  if (slug.isEmpty) {
    return 'theme-${DateTime.now().millisecondsSinceEpoch.toRadixString(36)}';
  }
  return _isReservedThemeId(slug) ? '$slug-custom' : slug;
}

/// Contraste do WCAG, de 1 (cores iguais) a 21 (preto e branco).
double contrastRatio(Color a, Color b) {
  final la = a.computeLuminance(), lb = b.computeLuminance();
  return la > lb ? (la + 0.05) / (lb + 0.05) : (lb + 0.05) / (la + 0.05);
}

/// Onde o visual escuro fica difícil de ler.
enum ContrastIssue { appText, tileText, accent }

/// Texto pede 4,5:1; o destaque (links e controles) pede 3:1.
List<ContrastIssue> themeContrastIssues(ThemeSettings s) {
  final preset = s.preset;
  final text = buildAppTheme(s, Brightness.dark).colorScheme.onSurface;
  // No estilo Sólido sem cor de texto no tema, o botão escolhe preto ou branco.
  final tileText = preset.foreground ??
      (s.effectiveTileStyle == DeckTileStyle.solid &&
              preset.tile.computeLuminance() > 0.55
          ? Colors.black
          : Colors.white);
  return [
    if (contrastRatio(text, preset.background) < 4.5 ||
        contrastRatio(text, preset.surface) < 4.5)
      ContrastIssue.appText,
    if (contrastRatio(tileText, preset.tile) < 4.5) ContrastIssue.tileText,
    if (contrastRatio(s.effectiveAccent, preset.background) < 3) ContrastIssue.accent,
  ];
}
