import 'dart:convert';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/config/appearance_settings_page.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:shared_preferences/shared_preferences.dart';

Map<String, dynamic> _theme({
  String id = 'rosa-noite',
  String name = 'Rosa da noite',
  String accent = '#FF4081',
  Map<String, String> extraColors = const {},
}) =>
    {
      'format': 1,
      'id': id,
      'name': name,
      'colors': {
        'accent': accent,
        'background': '#12080F',
        'surface': '#1F0F1A',
        'tile': '#2A1523',
        'outline': '#F8D7E6',
        ...extraColors,
      },
      'tileStyle': 'frame',
    };

void main() {
  final ctrl = ThemeController.instance;

  setUp(() {
    SharedPreferences.setMockInitialValues({});
    ctrl.settings.value = const ThemeSettings();
    ctrl.forgetInstalled();
  });

  group('arquivo de tema', () {
    test('lê o formato e ignora campos desconhecidos', () {
      final t = themeFromJson({..._theme(), 'author': 'alguém', 'script': 'x'});
      expect(t.id, 'rosa-noite');
      expect(t.accent, const Color(0xFFFF4081));
      expect(t.tileStyle, DeckTileStyle.frame);
      expect(t.activeColor, isNull);
      expect(t.foreground, isNull);
      expect(t.installed, isTrue);
    });

    test('o nome do arquivo não passa pela tradução', () {
      AppLanguage.choice.value = 'en';
      addTearDown(() => AppLanguage.choice.value = 'pt');
      expect(themeFromJson(_theme(name: 'Salvar')).name, 'Salvar');
    });

    test('ida e volta, com as cores opcionais', () {
      final json = _theme(extraColors: {'active': '#00AA55', 'foreground': '#FFEEDD'});
      final t = themeFromJson(jsonDecode(encodeThemeFile(themeFromJson(json))));
      expect(themeToJson(t), json);
    });

    test('recusa o que não dá para usar', () {
      final bad = <Object?>[
        null,
        'texto',
        {..._theme()}..remove('format'),
        {..._theme(), 'format': 2},
        {..._theme(), 'format': '1'},
        {..._theme(), 'id': '../fora'},
        {..._theme(), 'id': 'Maiusculo'},
        {..._theme(), 'id': 'neon'},
        {..._theme(), 'id': 'nul'},
        {..._theme(), 'id': 'a' * 65},
        {..._theme(), 'name': '   '},
        {..._theme(), 'name': 'a' * 41},
        {..._theme(), 'tileStyle': 'glass'},
        {..._theme()}..remove('colors'),
        _theme(accent: 'red'),
        _theme(accent: '#FFF'),
        _theme(extraColors: {'active': '#GG0000'}),
      ];
      for (final json in bad) {
        expect(() => themeFromJson(json), throwsFormatException, reason: '$json');
      }
    });

    test('id a partir do nome', () {
      expect(themeIdFromName('  Âmbar Escuro! '), 'ambar-escuro');
      expect(themeIdFromName('Neon'), 'neon-custom');
      expect(themeIdFromName('CON'), 'con-custom');
      expect(themeIdFromName('थीम'), startsWith('theme-'));
      expect(isValidThemeId(themeIdFromName('x' * 200)), isTrue);
    });

    test('exportar o visual leva destaque e estilo trocados', () {
      final s = const ThemeSettings(presetId: 'oled').copyWith(
        accent: () => const Color(0xFF66BB6A),
        tileStyle: () => DeckTileStyle.solid,
      );
      final t = themeFromJson(themeToJson(themeFromLook(s, 'OLED verde')));
      expect(t.id, 'oled-verde');
      expect(t.accent, const Color(0xFF66BB6A));
      expect(t.background, presetById('oled').background);
      expect(t.tileStyle, DeckTileStyle.solid);
    });

    test('tema instalado exportado com o mesmo nome mantém o id', () {
      final s = const ThemeSettings().withPreset(themeFromJson(_theme(id: 'meu_id')));
      expect(themeFromLook(s, 'Rosa da noite').id, 'meu_id');
      expect(themeFromLook(s, 'Outra rosa').id, 'outra-rosa');
    });
  });

  group('visual', () {
    DeckTheme deck(ThemeSettings s) =>
        buildAppTheme(s, Brightness.dark).extension<DeckTheme>()!;

    test('sem as cores opcionais fica como antes', () {
      final d = deck(const ThemeSettings().withPreset(themeFromJson(_theme())));
      expect(d.activeColor, const Color(0xFFB71C1C));
      expect(d.foreground, Colors.white);
      expect(d.solidForeground, isNull);
    });

    test('cor de ativo e de texto do tema valem no deck', () {
      final d = deck(const ThemeSettings().withPreset(themeFromJson(
          _theme(extraColors: {'active': '#00AA55', 'foreground': '#FFEEDD'}))));
      expect(d.activeColor, const Color(0xFF00AA55));
      expect(d.foreground, const Color(0xFFFFEEDD));
      expect(d.solidForeground, const Color(0xFFFFEEDD));
    });

    testWidgets('no Sólido, a cor de texto vale só no botão sem cor própria',
        (tester) async {
      final s = const ThemeSettings()
          .withPreset(themeFromJson(_theme(extraColors: {'foreground': '#FFEEDD'})))
          .copyWith(tileStyle: () => DeckTileStyle.solid);
      final seen = <String, Color>{};
      Widget probe(String key, {Color? color, bool active = false}) => SizedBox(
            width: 80,
            height: 80,
            child: DeckTile(
              color: color,
              active: active,
              child: Builder(builder: (context) {
                seen[key] = DeckTile.foregroundOf(context);
                return const SizedBox();
              }),
            ),
          );
      await tester.pumpWidget(MaterialApp(
        theme: buildAppTheme(s, Brightness.dark),
        home: Column(children: [
          probe('tema'),
          probe('cor', color: Colors.yellow),
          probe('ativo', active: true),
        ]),
      ));
      expect(seen['tema'], const Color(0xFFFFEEDD));
      expect(seen['cor'], Colors.black87);
      expect(seen['ativo'], Colors.white);
    });

    test('os temas do app não disparam o aviso de contraste', () {
      for (final p in kThemePresets) {
        expect(themeContrastIssues(const ThemeSettings().withPreset(p)), isEmpty,
            reason: p.id);
      }
    });

    test('destaque apagado é ajustado nos controles, sem mexer no deck', () {
      final s = const ThemeSettings()
          .withPreset(themeFromJson(_theme(accent: '#333333')));
      for (final brightness in Brightness.values) {
        final theme = buildAppTheme(s, brightness);
        final primary = theme.colorScheme.primary;
        expect(contrastRatio(primary, theme.scaffoldBackgroundColor),
            greaterThanOrEqualTo(3), reason: '$brightness');
        expect(contrastRatio(primary, theme.colorScheme.onPrimary),
            greaterThanOrEqualTo(3), reason: '$brightness');
      }
      expect(deck(s).accent, const Color(0xFF333333));
    });

    test('o ajuste não muda o destaque dos temas do app no escuro', () {
      for (final p in kThemePresets) {
        for (final accent in [p.accent, ...kAccentChoices]) {
          final s = const ThemeSettings()
              .withPreset(p)
              .copyWith(accent: () => accent);
          expect(buildAppTheme(s, Brightness.dark).colorScheme.primary, accent,
              reason: '${p.id} $accent');
        }
      }
    });

    test('tema claro demais avisa', () {
      final json = _theme(accent: '#EEEEEE');
      json['colors'] = {
        'accent': '#EEEEEE',
        'background': '#FFFFFF',
        'surface': '#F5F5F5',
        'tile': '#EEEEEE',
        'outline': '#000000',
      };
      expect(themeContrastIssues(const ThemeSettings().withPreset(themeFromJson(json))),
          ContrastIssue.values);
    });
  });

  group('aparelho', () {
    Future<ThemeSettings> reopen() async {
      ctrl.settings.value = const ThemeSettings();
      await ctrl.load();
      return ctrl.settings.value;
    }

    Future<void> choose(Map<String, dynamic> json) =>
        ctrl.update(ctrl.settings.value.withPreset(themeFromJson(json)));

    test('o tema instalado escolhido volta na abertura sem o PC', () async {
      await choose(_theme());
      final s = await reopen();
      expect(s.presetId, 'rosa-noite');
      expect(s.preset.accent, const Color(0xFFFF4081));
    });

    test('trocar para um tema do app apaga a cópia', () async {
      await choose(_theme());
      await ctrl.update(ctrl.settings.value.withPreset(presetById('neon')));
      final prefs = await SharedPreferences.getInstance();
      expect(prefs.getString('theme_custom'), isNull);
      expect((await reopen()).presetId, 'neon');
    });

    test('cópia estragada ou de outro tema cai no Clássico', () async {
      for (final cached in ['{', '{"format":9}', jsonEncode(_theme(id: 'outro'))]) {
        SharedPreferences.setMockInitialValues(
            {'theme_preset': 'rosa-noite', 'theme_custom': cached, 'theme_mode': 'light'});
        final s = await reopen();
        expect(s.presetId, 'classico', reason: cached);
        expect(s.mode, ThemeMode.light, reason: 'o resto das preferências fica');
      }
    });

    test('mudou no PC: atualiza a cópia e mantém o destaque trocado', () async {
      await choose(_theme());
      await ctrl.update(ctrl.settings.value.copyWith(accent: () => Colors.green));
      await ctrl.syncInstalled(() async => [_theme(name: 'Rosa 2', accent: '#112233')]);
      expect(ctrl.settings.value.preset.name, 'Rosa 2');
      final s = await reopen();
      expect(s.preset.accent, const Color(0xFF112233));
      expect(s.effectiveAccent.toARGB32(), Colors.green.toARGB32());
    });

    test('excluído no PC: continua com a cópia do aparelho', () async {
      await choose(_theme());
      await ctrl.syncInstalled(() async => [_theme(id: 'outro')]);
      expect(ctrl.installed.value!.map((t) => t.id), ['outro']);
      expect((await reopen()).preset.name, 'Rosa da noite');
    });

    test('sem resposta do PC, nada muda e a lista fica desconhecida', () async {
      await choose(_theme());
      await ctrl.syncInstalled(() async => [_theme()]);
      await ctrl.syncInstalled(() async => throw Exception('offline'));
      expect(ctrl.installed.value, isNull);
      expect(ctrl.settings.value.presetId, 'rosa-noite');
    });

    test('item inválido do PC fica de fora da lista', () async {
      await ctrl.syncInstalled(() async => [_theme(), {'format': 2}, 'x']);
      expect(ctrl.installed.value!.map((t) => t.id), ['rosa-noite']);
    });

    test('resposta atrasada do PC anterior é ignorada', () async {
      final old = Future<List<Object?>>.delayed(
          const Duration(milliseconds: 20), () => [_theme(id: 'antigo')]);
      final pending = ctrl.syncInstalled(() => old);
      ctrl.forgetInstalled();
      await pending;
      expect(ctrl.installed.value, isNull);
    });
  });

  testWidgets('a tela Aparência lista os instalados junto dos temas do app',
      (tester) async {
    tester.view.physicalSize = const Size(400, 2400);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    ctrl.settings.value =
        const ThemeSettings().withPreset(themeFromJson(_theme(name: 'Só daqui')));

    await tester.pumpWidget(const MaterialApp(home: AppearanceSettingsPage()));
    await tester.pumpAndSettle();
    // Sem PC: o tema em uso aparece, sem afirmar que ele sumiu e sem excluir.
    expect(find.text('Só daqui'), findsOneWidget);
    expect(find.textContaining('não está neste PC'), findsNothing);
    expect(find.byIcon(Icons.delete_outline), findsNothing);
    expect(find.text('Exportar visual atual'), findsOneWidget);
    // Fora do navegador não dá para escolher arquivo.
    expect(find.text('Importar tema'), findsNothing);

    ctrl.installed.value = [themeFromJson(_theme(id: 'outro', name: 'Do PC'))];
    await tester.pumpAndSettle();
    expect(find.text('Do PC'), findsOneWidget);
    expect(find.byIcon(Icons.delete_outline), findsOneWidget);
    expect(find.textContaining('não está neste PC'), findsOneWidget);

    await tester.tap(find.text('Clássico'));
    await tester.pumpAndSettle();
    expect(ctrl.settings.value.presetId, 'classico');
    expect(find.text('Só daqui'), findsNothing);
    expect(tester.takeException(), isNull);
  });
}
