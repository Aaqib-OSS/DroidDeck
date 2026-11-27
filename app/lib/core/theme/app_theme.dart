import 'package:droiddeck/core/i18n/i18n.dart';
import 'package:flutter/material.dart';

import 'deck_theme.dart';
import 'theme_file.dart' show contrastRatio;

/// Tema nomeado: define o visual escuro inteiro (fundo, superfícies, destaque e
/// estilo dos botões). O claro deriva da cor de destaque.
@immutable
class ThemePreset {
  const ThemePreset({
    required this.id,
    required String name,
    required this.accent,
    required this.background,
    required this.surface,
    required this.tile,
    required this.outline,
    required this.tileStyle,
    this.activeColor,
    this.foreground,
    this.installed = false,
  }) : ptName = name;

  final String id;
  /// Nome em português (chave de tradução); a tela usa [name]. Nos temas instalados é
  /// o nome que veio no arquivo, sem tradução.
  final String ptName;
  String get name => installed ? ptName : tr(ptName);
  final Color accent;
  final Color background;
  final Color surface;
  final Color tile;
  final Color outline;
  final DeckTileStyle tileStyle;

  /// Cor de "ligado" dos botões sem cor de ativo própria; nula usa o vermelho padrão.
  final Color? activeColor;

  /// Ícone e texto sobre os botões; nula mantém o branco (no Sólido, preto ou branco
  /// conforme o fundo).
  final Color? foreground;

  /// Veio de um arquivo de tema (ver theme_file.dart).
  final bool installed;
}

/// Amarelo do logo (e do site): o destaque padrão do DroidDeck.
const kBrandYellow = Color(0xFFFDD400);

const kThemePresets = <ThemePreset>[
  ThemePreset(
    id: 'classico',
    name: 'Clássico',
    // O amarelo do logo, sobre o quase-preto do site.
    accent: kBrandYellow,
    background: Color(0xFF0D0D0F),
    surface: Color(0xFF18181C),
    tile: Color(0xFF2A2A30),
    outline: Color(0xFFE4E4E7),
    tileStyle: DeckTileStyle.solid,
  ),
  ThemePreset(
    id: 'neon',
    name: 'Neon',
    accent: Color(0xFF4FC3F7),
    background: Color(0xFF0B1020),
    surface: Color(0xFF141A2E),
    tile: Color(0xFF111729),
    outline: Color(0xFFDCE6FF),
    tileStyle: DeckTileStyle.frame,
  ),
  ThemePreset(
    id: 'oled',
    name: 'OLED',
    accent: Color(0xFFFFFFFF),
    background: Color(0xFF000000),
    surface: Color(0xFF0D0D0D),
    tile: Color(0xFF000000),
    outline: Color(0xFF8A8A8A),
    tileStyle: DeckTileStyle.outline,
  ),
  ThemePreset(
    id: 'ambar',
    name: 'Âmbar',
    accent: Color(0xFFFFB300),
    background: Color(0xFF15120B),
    surface: Color(0xFF221D13),
    tile: Color(0xFF2E2719),
    outline: Color(0xFFFFE0A3),
    tileStyle: DeckTileStyle.solid,
  ),
  ThemePreset(
    id: 'synthwave',
    name: 'Synthwave',
    accent: Color(0xFFE040FB),
    background: Color(0xFF140A24),
    surface: Color(0xFF211338),
    tile: Color(0xFF1A0F2E),
    outline: Color(0xFFF3C6FF),
    tileStyle: DeckTileStyle.frame,
  ),
];

/// Cores oferecidas para trocar o destaque do tema.
const kAccentChoices = <Color>[
  kBrandYellow, // amarelo DroidDeck
  Color(0xFF42A5F5), // azul
  Color(0xFF4FC3F7), // ciano
  Color(0xFF26A69A), // verde-água
  Color(0xFF66BB6A), // verde
  Color(0xFFFFB300), // âmbar
  Color(0xFFFF7043), // laranja
  Color(0xFFEF5350), // vermelho
  Color(0xFFEC407A), // rosa
  Color(0xFFAB47BC), // roxo
  Color(0xFF7E57C2), // violeta
];

ThemePreset presetById(String? id) => kThemePresets.firstWhere(
  (p) => p.id == id,
  orElse: () => kThemePresets.first,
);

/// Escolhas do usuário. Destaque e estilo nulos seguem o tema escolhido.
@immutable
class ThemeSettings {
  const ThemeSettings({
    this.presetId = 'classico',
    this.mode = ThemeMode.dark,
    this.accent,
    this.tileStyle,
    this.customPreset,
  });

  final String presetId;
  final ThemeMode mode;
  final Color? accent;
  final DeckTileStyle? tileStyle;

  /// Definição do tema instalado escolhido. Anda junto com a escolha (e é guardada no
  /// aparelho) para valer na abertura e sem o PC.
  final ThemePreset? customPreset;

  ThemePreset get preset => customPreset != null && customPreset!.id == presetId
      ? customPreset!
      : presetById(presetId);
  Color get effectiveAccent => accent ?? preset.accent;
  DeckTileStyle get effectiveTileStyle => tileStyle ?? preset.tileStyle;

  ThemeSettings copyWith({
    String? presetId,
    ThemeMode? mode,
    Color? Function()? accent,
    DeckTileStyle? Function()? tileStyle,
    ThemePreset? customPreset,
  }) {
    return ThemeSettings(
      presetId: presetId ?? this.presetId,
      mode: mode ?? this.mode,
      accent: accent != null ? accent() : this.accent,
      tileStyle: tileStyle != null ? tileStyle() : this.tileStyle,
      customPreset: customPreset ?? this.customPreset,
    );
  }

  /// Escolhe um tema: destaque e estilo voltam a ser os dele.
  ThemeSettings withPreset(ThemePreset p) => ThemeSettings(
        presetId: p.id,
        mode: mode,
        customPreset: p.installed ? p : null,
      );
}

Color _onColor(Color c) =>
    c.computeLuminance() > 0.45 ? Colors.black : Colors.white;

/// A cor dos controles precisa aparecer sobre [backgrounds]: abaixo de 3:1 (o mesmo limite
/// do aviso de contraste), vai clareando ou escurecendo até chegar a 4,5:1, o de texto. Se
/// os fundos forem tão diferentes que nenhum lado chega lá, fica no melhor dos dois.
Color readableAccent(Color accent, List<Color> backgrounds) {
  double worst(Color c) => backgrounds
      .map((b) => contrastRatio(c, b))
      .reduce((a, b) => a < b ? a : b);
  if (worst(accent) >= 3) return accent;
  final target =
      worst(Colors.white) >= worst(Colors.black) ? Colors.white : Colors.black;
  for (var step = 1; step < 20; step++) {
    final candidate = Color.lerp(accent, target, step / 20)!;
    if (worst(candidate) >= 4.5) return candidate;
  }
  return target;
}

ThemeData buildAppTheme(ThemeSettings s, Brightness brightness) {
  final preset = s.preset;
  final accent = s.effectiveAccent;
  final style = s.effectiveTileStyle;
  final dark = brightness == Brightness.dark;

  // No tema claro, um destaque muito claro (o amarelo) vira texto ilegível sobre branco:
  // escurece até ter contraste, mantendo o tom.
  var primary = !dark && accent.computeLuminance() > 0.4
      ? HSLColor.fromColor(accent).withLightness(0.30).toColor()
      : accent;
  var scheme = ColorScheme.fromSeed(
    seedColor: accent,
    brightness: brightness,
  );
  // Com um destaque apagado, "Cancelar" e "Importar tema" sumiam. O deck continua com a
  // cor do tema; só os controles são ajustados.
  if (dark) {
    primary = readableAccent(primary, [preset.background, preset.surface]);
  } else if (preset.installed) {
    primary = readableAccent(primary, [scheme.surface]);
  }
  scheme = scheme.copyWith(primary: primary, onPrimary: _onColor(primary));

  DeckTheme deck;
  Color scaffold;
  if (dark) {
    // Superfícies do tema, em degraus a partir do fundo.
    Color step(double t) => Color.lerp(preset.background, preset.outline, t)!;
    scheme = scheme.copyWith(
      surface: preset.surface,
      surfaceContainerLowest: preset.background,
      surfaceContainerLow: step(0.04),
      surfaceContainer: step(0.07),
      surfaceContainerHigh: step(0.10),
      surfaceContainerHighest: step(0.14),
      outlineVariant: preset.outline.withValues(alpha: 0.16),
    );
    scaffold = preset.background;
    deck = DeckTheme(
      tileStyle: style,
      background: preset.background,
      tileColor: preset.tile,
      emptyTileColor: Color.lerp(preset.background, preset.tile, 0.6)!,
      outline: preset.outline,
      foreground: preset.foreground ?? Colors.white,
      solidForeground: preset.foreground,
      accent: accent,
      activeColor: preset.activeColor ?? const Color(0xFFB71C1C),
    );
  } else {
    scaffold = scheme.surface;
    deck = DeckTheme.fromScheme(scheme, style: style);
  }

  // Controles com cantos de 12 px (DESIGN.md: "control"), não pílulas.
  final controlShape = RoundedRectangleBorder(borderRadius: BorderRadius.circular(12));
  final controlStyle = ButtonStyle(shape: WidgetStatePropertyAll(controlShape));

  return ThemeData(
    colorScheme: scheme,
    scaffoldBackgroundColor: scaffold,
    appBarTheme: AppBarTheme(
      backgroundColor: scaffold,
      surfaceTintColor: Colors.transparent,
    ),
    filledButtonTheme: FilledButtonThemeData(style: controlStyle),
    elevatedButtonTheme: ElevatedButtonThemeData(style: controlStyle),
    outlinedButtonTheme: OutlinedButtonThemeData(style: controlStyle),
    // Aviso de baixo no escuro do deck: superfície do painel com borda fina, ação no
    // destaque, flutuando (não cobre a barra nem o botão de tela cheia por inteiro).
    // O padrão do Material era uma faixa clara, a única luz forte num quarto escuro.
    snackBarTheme: SnackBarThemeData(
      behavior: SnackBarBehavior.floating,
      backgroundColor: dark ? preset.surface : scheme.inverseSurface,
      contentTextStyle: TextStyle(color: dark ? const Color(0xFFF4F4F5) : scheme.onInverseSurface),
      actionTextColor: dark ? primary : scheme.inversePrimary,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(12),
        side: dark ? BorderSide(color: preset.outline.withValues(alpha: 0.16)) : BorderSide.none,
      ),
      insetPadding: const EdgeInsets.fromLTRB(16, 0, 88, 16),
    ),
    // Foco do teclado visível no configurador (o padrão some no quase-preto).
    focusColor: primary.withValues(alpha: dark ? 0.28 : 0.20),
    extensions: [deck],
  );
}

/// builder do MaterialApp: em tela larga (configurador no navegador), o aviso de baixo
/// tem largura de aviso, centralizado, em vez de uma faixa de ponta a ponta.
Widget narrowSnackBars(BuildContext context, Widget? child) {
  if (MediaQuery.sizeOf(context).width < 640) return child!;
  final t = Theme.of(context);
  return Theme(
    data: t.copyWith(snackBarTheme: t.snackBarTheme.copyWith(width: 480)),
    child: child!,
  );
}
