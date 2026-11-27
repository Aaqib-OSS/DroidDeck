import 'dart:convert';

import 'package:droiddeck/core/i18n/i18n.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:shared_preferences/shared_preferences.dart';
import 'package:signals_flutter/signals_flutter.dart';

import 'app_theme.dart';
import 'deck_theme.dart';
import 'theme_file.dart';

/// Guarda a aparência escolhida e a persiste no aparelho. O MaterialApp observa
/// [settings], então qualquer mudança vale na hora.
class ThemeController {
  ThemeController._();
  static final instance = ThemeController._();

  static const _presetKey = 'theme_preset';
  static const _modeKey = 'theme_mode';
  static const _accentKey = 'theme_accent';
  static const _tileStyleKey = 'theme_tile_style';
  static const _customKey = 'theme_custom';
  static const _deckOnlyKey = 'deck_only';
  static const _hapticsKey = 'haptics';
  static const _autoProfileKey = 'auto_profile';

  final settings = signal(const ThemeSettings());

  /// Temas instalados no PC em uso; null enquanto o PC não respondeu.
  final installed = signal<List<ThemePreset>?>(null);
  int _syncSeq = 0;

  /// Esconde a aba de áudio: o app abre direto no deck, em tela cheia.
  final deckOnly = signal(false);

  /// Vibração ao tocar num botão do deck.
  final haptics = signal(Haptics.light);

  /// Seguir o perfil do app em foco no PC.
  final autoProfile = signal(true);

  Future<void> load() async {
    try {
      final prefs = await SharedPreferences.getInstance();
      final accent = prefs.getInt(_accentKey);
      final presetId = prefs.getString(_presetKey);
      final cached = _readTheme(_decodeJson(prefs.getString(_customKey)));
      final custom = cached?.id == presetId ? cached : null;
      settings.value = ThemeSettings(
        presetId: custom?.id ?? presetById(presetId).id,
        customPreset: custom,
        mode:
            ThemeMode.values.asNameMap()[prefs.getString(_modeKey)] ??
            // Escuro por padrão: o deck fica ao lado do monitor, muitas vezes num
            // quarto escuro durante a live. Quem quiser escolhe "Sistema" ou "Claro".
            ThemeMode.dark,
        accent: accent != null ? Color(accent) : null,
        tileStyle: DeckTileStyle.values
            .asNameMap()[prefs.getString(_tileStyleKey)],
      );
      deckOnly.value = prefs.getBool(_deckOnlyKey) ?? false;
      autoProfile.value = prefs.getBool(_autoProfileKey) ?? true;
      haptics.value =
          Haptics.values.asNameMap()[prefs.getString(_hapticsKey)] ??
          Haptics.light;
    } catch (_) {
      // Preferências ilegíveis: fica no padrão em vez de travar o startup.
    }
  }

  static Object? _decodeJson(String? raw) {
    if (raw == null) return null;
    try {
      return jsonDecode(raw);
    } catch (_) {
      return null;
    }
  }

  /// Null para o que não é um tema que este app saiba usar.
  static ThemePreset? _readTheme(Object? json) {
    try {
      return themeFromJson(json);
    } on FormatException {
      return null;
    }
  }

  /// Atualiza a lista de temas do PC e a cópia do tema em uso, se ele mudou lá. Um tema
  /// em uso que não está no PC (excluído, ou outro PC pareado) continua valendo pela
  /// cópia do aparelho: a tela Aparência avisa, e a pessoa troca quando quiser. Sem
  /// resposta (PC desligado ou versão sem temas), o visual não muda.
  Future<void> syncInstalled(Future<List<Object?>> Function() fetch) async {
    final seq = ++_syncSeq;
    final List<ThemePreset> themes;
    try {
      themes = (await fetch()).map(_readTheme).nonNulls.toList();
    } catch (_) {
      if (seq == _syncSeq) installed.value = null;
      return;
    }
    // Uma consulta mais nova (ou a troca de PC) já passou na frente.
    if (seq != _syncSeq) return;
    installed.value = themes;
    final current = settings.value;
    if (!current.preset.installed) return;
    for (final fresh in themes) {
      if (fresh.id != current.presetId) continue;
      if (encodeThemeFile(fresh) == encodeThemeFile(current.preset)) return;
      try {
        await update(current.copyWith(customPreset: fresh));
      } catch (_) {
        // Não deu para gravar: o visual novo vale nesta sessão.
      }
      return;
    }
  }

  /// Trocou de PC: a lista era do outro.
  void forgetInstalled() {
    _syncSeq++;
    installed.value = null;
  }

  Future<void> setDeckOnly(bool value) async {
    deckOnly.value = value;
    final prefs = await SharedPreferences.getInstance();
    await prefs.setBool(_deckOnlyKey, value);
  }

  Future<void> setAutoProfile(bool value) async {
    autoProfile.value = value;
    final prefs = await SharedPreferences.getInstance();
    await prefs.setBool(_autoProfileKey, value);
  }

  Future<void> setHaptics(Haptics value) async {
    haptics.value = value;
    value.play();
    final prefs = await SharedPreferences.getInstance();
    await prefs.setString(_hapticsKey, value.name);
  }

  /// Vibra no toque de um botão, conforme a preferência.
  void tapFeedback() => haptics.value.play();

  /// Vibração forte, independente da intensidade escolhida (fim de um timer). Só não
  /// vibra com a vibração desligada.
  void alertFeedback() {
    if (haptics.value != Haptics.off) HapticFeedback.heavyImpact();
  }

  Future<void> update(ThemeSettings next) async {
    settings.value = next;
    final prefs = await SharedPreferences.getInstance();
    if (next.preset.installed) {
      await prefs.setString(_customKey, jsonEncode(themeToJson(next.preset)));
    } else {
      await prefs.remove(_customKey);
    }
    await prefs.setString(_presetKey, next.presetId);
    await prefs.setString(_modeKey, next.mode.name);
    if (next.accent != null) {
      await prefs.setInt(_accentKey, next.accent!.toARGB32());
    } else {
      await prefs.remove(_accentKey);
    }
    if (next.tileStyle != null) {
      await prefs.setString(_tileStyleKey, next.tileStyle!.name);
    } else {
      await prefs.remove(_tileStyleKey);
    }
  }
}

enum Haptics {
  off('Desligada'),
  light('Leve'),
  medium('Média'),
  heavy('Forte');

  const Haptics(this.ptLabel);

  /// Rótulo em português (chave de tradução); a tela usa [label].
  final String ptLabel;
  String get label => tr(ptLabel);

  void play() {
    switch (this) {
      case Haptics.off:
        return;
      case Haptics.light:
        HapticFeedback.lightImpact();
      case Haptics.medium:
        HapticFeedback.mediumImpact();
      case Haptics.heavy:
        HapticFeedback.heavyImpact();
    }
  }
}
