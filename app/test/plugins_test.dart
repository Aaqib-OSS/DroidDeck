import 'dart:convert';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/config/plugins_page.dart';
import 'package:droiddeck/src/plugins/plugin_action_editor.dart';
import 'package:droiddeck/src/plugins/plugin_image.dart';
import 'package:droiddeck/src/plugins/plugin_key.dart';
import 'package:droiddeck/src/plugins/plugin_look_store.dart';
import 'package:droiddeck/src/plugins/plugin_models.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:droiddeck/src/stream_deck/actions/action_catalog.dart';
import 'package:droiddeck/src/stream_deck/actions/action_picker.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/action_editor.dart';
import 'package:droiddeck/src/stream_deck/widgets/button_property_panel.dart';
import 'package:droiddeck/src/stream_deck/widgets/dynamic_deck_button.dart';
import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:get_it/get_it.dart';
import 'package:mocktail/mocktail.dart';
import 'package:shared_preferences/shared_preferences.dart';

class _Client extends Mock implements DroidDeckClient {}

/// PNG de 1×1.
const _png = 'data:image/png;base64,'
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==';

String _svg(String body) => 'data:image/svg+xml;base64,${base64Encode(utf8.encode(
        '<svg xmlns="http://www.w3.org/2000/svg" width="72" height="72">$body</svg>'))}';

Map<String, dynamic> _look({
  String? title = 'Do plugin',
  String? image = _png,
  bool showTitle = true,
  String status = 'running',
  String alignment = 'bottom',
  String? color,
}) =>
    {
      'plugin': 'com.example.counter',
      'action': 'com.example.counter.increment',
      'title': title,
      'image': image,
      'state': 0,
      'showTitle': showTitle,
      'titleAlignment': alignment,
      'titleColor': color,
      'fontSize': null,
      'status': status,
    };

DeckAction _pluginAction([String action = 'com.example.counter.increment']) => DeckAction(
    type: 'plugin', parameters: {'plugin': 'com.example.counter', 'action': action});

DeckButton _button({
  String id = 'b1',
  String? label,
  DeckAction? action,
  DeckAction? longPress,
  bool toggle = false,
  DeckAction? activeAction,
  String? iconName,
}) =>
    DeckButton(
      id: id,
      row: 0,
      column: 0,
      label: label,
      action: action ?? _pluginAction(),
      longPressAction: longPress,
      toggle: toggle,
      activeAction: activeAction,
      iconName: iconName,
    );

Map<String, dynamic> _overview({bool enabled = true, Object? node, List<Object>? plugins}) => {
      'experimental': true,
      'enabled': enabled,
      'node': enabled ? (node ?? {'found': true, 'version': '24.1.0'}) : null,
      'plugins': plugins ?? [_pluginJson()],
    };

Map<String, dynamic> _pluginJson({String status = 'running', int buttons = 2}) => {
      'id': 'com.example.counter',
      'name': 'Contador de teste',
      'version': '1.0.0.0',
      'author': 'DroidDeck',
      'description': 'Conta toques.',
      'runtime': 'node',
      'requiredNode': 24,
      'enabled': true,
      'status': status,
      'error': null,
      'buttons': buttons,
      'icon': _svg('<rect width="72" height="72" fill="#fff"/>'),
      'actions': [
        {
          'id': 'com.example.counter.increment',
          'name': 'Contar',
          'tooltip': 'Soma um a cada toque',
          'icon': _png,
          'controllers': ['Keypad'],
          'supported': true,
          'hasPropertyInspector': false,
          'listed': true,
          'states': 2,
        },
        {
          'id': 'com.example.counter.settings',
          'name': 'Com ajustes',
          'supported': true,
          'hasPropertyInspector': true,
          'listed': true,
        },
        {'id': 'com.example.counter.dial', 'name': 'Só dial', 'supported': false, 'listed': true},
        {'id': 'com.example.counter.hidden', 'name': 'Escondida', 'supported': true, 'listed': false},
      ],
    };

void main() {
  late SignalRService sr;
  late _Client client;

  setUp(() {
    SharedPreferences.setMockInitialValues({});
    sr = SignalRService();
    client = _Client();
    GetIt.I.registerSingleton<SignalRService>(sr);
    GetIt.I.registerSingleton<DroidDeckClient>(client);
    when(() => client.getActionSchema()).thenAnswer((_) async => <Map<String, dynamic>>[]);
    when(() => client.getActionState(any())).thenAnswer((_) async => null);
    when(() => client.getJson('/api/plugins')).thenAnswer((_) async => _overview());
    sr.plugins.applyState({'enabled': true, 'buttons': <String, dynamic>{}});
  });

  tearDown(GetIt.I.reset);

  group('modelos', () {
    test('lê o visual e tolera o que não conhece', () {
      final look = PluginLook.fromJson(_look(alignment: 'middle', color: '#ff0000'))!;
      expect(look.title, 'Do plugin');
      expect(look.titleAlignment, PluginTitleAlignment.middle);
      expect(look.titleColor, '#ff0000');
      expect(look.status, PluginKeyStatus.running);
      expect(look, PluginLook.fromJson(_look(alignment: 'middle', color: '#ff0000')));

      final odd = PluginLook.fromJson({'status': 'novidade', 'titleAlignment': 'x', 'title': 3})!;
      expect(odd.status, PluginKeyStatus.unavailable);
      expect(odd.titleAlignment, PluginTitleAlignment.bottom);
      expect(odd.title, isNull);
      expect(odd.showTitle, isTrue);
      expect(PluginLook.fromJson(null), isNull);
    });

    test('lê a lista de plugins e sabe quando falta Node', () {
      final overview = PluginOverview.fromJson(_overview());
      final plugin = overview.plugins.single;
      expect(plugin.requiredNode, 24);
      expect(plugin.selectableActions.map((a) => a.name), ['Contar', 'Com ajustes']);
      expect(overview.lacksNode(plugin), isFalse);
      expect(
          PluginOverview.fromJson(_overview(node: {'found': false})).lacksNode(plugin), isTrue);
      expect(
          PluginOverview.fromJson(_overview(node: {'found': true, 'version': 'v20.11.0'}))
              .lacksNode(plugin),
          isTrue);
      // Desligado o PC nem procura o Node: nada a avisar.
      expect(PluginOverview.fromJson(_overview(enabled: false)).lacksNode(plugin), isFalse);
    });

    test('feedback inválido é ignorado', () {
      expect(PluginFeedback.fromJson({'buttonId': 'a', 'slot': 'tap', 'kind': 'ok'})!.ok, isTrue);
      expect(PluginFeedback.fromJson({'buttonId': 'a', 'kind': 'alert'})!.ok, isFalse);
      expect(PluginFeedback.fromJson({'buttonId': 'a', 'kind': 'outro'}), isNull);
      expect(PluginFeedback.fromJson({'kind': 'ok'}), isNull);
    });

    test('de qual gesto vem a cara do botão', () {
      final media = DeckAction(type: 'media');
      expect(pluginFaceSlot(_button(), on: false), 'tap');
      expect(pluginFaceSlot(_button(action: media, longPress: _pluginAction()), on: false), isNull);
      final two = _button(action: media, toggle: true, activeAction: _pluginAction());
      expect(pluginFaceSlot(two, on: false), isNull);
      expect(pluginFaceSlot(two, on: true), 'active');
      expect(usesPlugin(_button(action: media, longPress: _pluginAction())), isTrue);
      expect(usesPlugin(_button(action: media)), isFalse);
    });

    test('plugin é privilegiado mesmo fora do catálogo', () {
      expect(ActionPicker.isPrivileged(_pluginAction()), isTrue);
      expect(
          ActionPicker.isPrivileged(DeckAction(
              type: 'multi', parameters: {'steps': '[{"type":"plugin","parameters":{}}]'})),
          isTrue);
      expect(ActionCatalog.instance.titleOf('plugin'), 'Plugin (experimental)');
    });

    test('só data URI de imagem é aceito', () {
      expect(PluginImage.parse('https://example.com/a.png'), isNull);
      expect(PluginImage.parse('data:text/html;base64,PGI+'), isNull);
      expect(PluginImage.parse('data:image/png;base64,%%%'), isNull);
      expect(PluginImage.parse(null), isNull);
      expect(PluginImage.parse(_png)!.svg, isFalse);
      expect(PluginImage.parse(_svg(''))!.svg, isTrue);
      expect(PluginImage.parse('data:image/svg+xml,%3Csvg%2F%3E')!.svg, isTrue);
    });
  });

  group('visual ao vivo', () {
    test('uma mudança só avisa o botão dela', () {
      final store = PluginLookStore();
      var a = 0, b = 0;
      final stopA = effect(() {
        store.of('a').value;
        a++;
      });
      final stopB = effect(() {
        store.of('b').value;
        b++;
      });

      store.applyLook({'buttonId': 'a', 'slot': 'tap', 'look': _look()});
      store.applyLook({'buttonId': 'a', 'slot': 'tap', 'look': _look()}); // igual: nada
      expect((a, b), (2, 1));
      expect(store.of('a').value['tap']!.title, 'Do plugin');

      store.applyLook({'buttonId': 'a', 'slot': 'tap', 'look': null});
      expect(store.of('a').value, isEmpty);
      expect((a, b), (3, 1));
      stopA();
      stopB();
    });

    test('o estado inteiro substitui tudo, e limpar esquece', () {
      final store = PluginLookStore();
      store.applyLook({'buttonId': 'velho', 'slot': 'tap', 'look': _look()});
      store.applyState({
        'enabled': true,
        'buttons': {
          'novo': {'tap': _look(), 'longPress': _look(title: 'longo')},
        },
      });
      expect(store.enabled.value, isTrue);
      expect(store.of('velho').value, isEmpty);
      expect(store.of('novo').value.keys, ['tap', 'longPress']);

      store.clear();
      expect(store.enabled.value, isNull);
      expect(store.of('novo').value, isEmpty);
    });

    test('cair a conexão limpa as teclas', () async {
      sr.plugins.applyLook({'buttonId': 'a', 'slot': 'tap', 'look': _look()});
      await sr.dispose();
      expect(sr.plugins.of('a').value, isEmpty);
      expect(sr.plugins.enabled.value, isNull);
    });
  });

  group('tecla no deck', () {
    var taps = 0;
    setUp(() => taps = 0);

    Future<void> pump(WidgetTester tester, DeckButton button,
        {DeckTileStyle style = DeckTileStyle.solid, bool reduceMotion = false}) async {
      await tester.pumpWidget(MaterialApp(
        theme: ThemeData(extensions: [DeckTheme.fromScheme(const ColorScheme.dark(), style: style)]),
        home: MediaQuery(
          data: MediaQueryData(disableAnimations: reduceMotion),
          child: Center(
            child: SizedBox.square(
              dimension: 120,
              child: DynamicDeckButton(button: button, onTap: () => taps++, onLongPress: () {}),
            ),
          ),
        ),
      ));
      await tester.pump();
    }

    void push(Map<String, dynamic>? look, {String slot = 'tap', String id = 'b1'}) =>
        sr.plugins.applyLook({'buttonId': id, 'slot': slot, 'look': look});

    for (final style in DeckTileStyle.values) {
      testWidgets('imagem e título do plugin no estilo ${style.name}', (tester) async {
        push(_look());
        await pump(tester, _button(), style: style);

        expect(find.text('Do plugin'), findsOneWidget);
        expect(tester.widget<DeckTile>(find.byType(DeckTile)).bleed, isTrue);
        final image = tester.getSize(find.byType(PluginImage));
        // Ocupa a tecla: inteira na sólida, a tela de dentro nas outras.
        expect(image.width, greaterThan(style == DeckTileStyle.frame ? 90 : 110));
        await tester.tap(find.byType(DeckTile));
        expect(taps, 1);
        expect(tester.takeException(), isNull);
      });
    }

    testWidgets('o rótulo do usuário vale mais que o título do plugin', (tester) async {
      push(_look());
      await pump(tester, _button(label: 'Meu nome'));
      expect(find.text('Meu nome'), findsOneWidget);
      expect(find.text('Do plugin'), findsNothing);
    });

    testWidgets('showTitle falso esconde só o título do plugin', (tester) async {
      push(_look(showTitle: false));
      await pump(tester, _button());
      expect(find.text('Do plugin'), findsNothing);

      await pump(tester, _button(label: 'Meu nome'));
      expect(find.text('Meu nome'), findsOneWidget);
    });

    testWidgets('alinhamento e cor do título', (tester) async {
      push(_look(alignment: 'top', color: '#ff0000'));
      await pump(tester, _button());
      final title = tester.widget<Text>(find.text('Do plugin'));
      expect(title.style!.color, const Color(0xFFFF0000));
      expect(tester.getCenter(find.text('Do plugin')).dy,
          lessThan(tester.getCenter(find.byType(DeckTile)).dy));
    });

    testWidgets('ícone escolhido pelo usuário fica no lugar da imagem', (tester) async {
      push(_look());
      await pump(tester, _button(iconName: 'mic'));
      expect(find.byType(PluginImage), findsNothing);
      expect(find.byIcon(Icons.mic), findsOneWidget);
      expect(find.text('Do plugin'), findsOneWidget);
    });

    testWidgets('muda ao vivo e volta ao genérico quando o visual some', (tester) async {
      await pump(tester, _button());
      expect(find.byIcon(Icons.extension_outlined), findsOneWidget);

      push(_look(title: '7'));
      await tester.pump();
      expect(find.text('7'), findsOneWidget);

      sr.plugins.clear();
      await tester.pump();
      expect(find.text('7'), findsNothing);
      expect(find.byIcon(Icons.extension_outlined), findsOneWidget);
    });

    for (final (status, word) in [
      ('starting', 'Iniciando'),
      ('stopped', 'Parado'),
      ('failed', 'Falhou'),
      ('unavailable', 'Indisponível'),
    ]) {
      testWidgets('status $status é dito com palavra', (tester) async {
        push(_look(status: status));
        await pump(tester, _button());
        expect(find.text(word), findsOneWidget);

        push(_look(status: status, image: null));
        await tester.pump();
        expect(find.text(word), findsOneWidget);
      });
    }

    testWidgets('com os plugins desligados no PC a tecla diz isso', (tester) async {
      sr.plugins.applyState({'enabled': false, 'buttons': <String, dynamic>{}});
      await pump(tester, _button(label: 'Meu'));
      expect(find.text('Plugins desligados'), findsOneWidget);
      expect(find.text('Meu'), findsOneWidget);
    });

    testWidgets('dois estados: a cara do estado ligado quando existe', (tester) async {
      push(_look(title: 'desligado'));
      push(_look(title: 'ligado'), slot: 'active');
      await pump(tester, _button(toggle: true, activeAction: _pluginAction('outra')));
      expect(find.text('desligado'), findsOneWidget);

      sr.seedState('ReceiveButtonToggles', {'b1': true});
      await tester.pump();
      expect(find.text('ligado'), findsOneWidget);
      expect(tester.widget<DeckTile>(find.byType(DeckTile)).active, isTrue);
    });

    testWidgets('SVG com imagem embutida é desenhado', (tester) async {
      push(_look(
          image: _svg('<image href="$_png" width="72" height="72"/>'
              '<text x="36" y="46" font-size="28">7</text>')));
      await tester.runAsync(() async {
        await pump(tester, _button());
        await Future<void>.delayed(const Duration(milliseconds: 200));
      });
      await tester.pump();
      expect(find.byType(SvgPicture), findsOneWidget);
      expect(tester.takeException(), isNull);
    });

    for (final (name, image) in [
      ('SVG quebrado', 'data:image/svg+xml;base64,${base64Encode(utf8.encode('<svg><rect'))}'),
      ('PNG quebrado', 'data:image/png;base64,AAAA'),
      ('endereço da rede', 'https://example.invalid/a.png'),
      ('base64 quebrado', 'data:image/png;base64,@@@'),
    ]) {
      testWidgets('$name não quebra a tecla', (tester) async {
        push(_look(image: image));
        await tester.runAsync(() async {
          await pump(tester, _button());
          await Future<void>.delayed(const Duration(milliseconds: 200));
        });
        await tester.pump();
        // Erros de decodificação são tratados: a tecla continua de pé e apertável.
        expect(find.text('Do plugin'), findsOneWidget);
        await tester.tap(find.byType(DeckTile));
        expect(taps, 1);
        expect(find.byType(ErrorWidget), findsNothing);
        expect(tester.takeException(), isNull);
      });
    }

    for (final reduce in [false, true]) {
      testWidgets('ok e alerta aparecem e somem (reduzir movimento: $reduce)', (tester) async {
        final button = _button(
            action: DeckAction(type: 'media', parameters: {'command': 'next'}),
            longPress: _pluginAction());
        await pump(tester, button, reduceMotion: reduce);

        sr.plugins.applyFeedback({'buttonId': 'outro', 'slot': 'tap', 'kind': 'ok'});
        await tester.pump();
        expect(find.byKey(const ValueKey('plugin-ok')), findsNothing);

        sr.plugins.applyFeedback({'buttonId': 'b1', 'slot': 'longPress', 'kind': 'alert'});
        await tester.pump();
        if (!reduce) await tester.pump(const Duration(milliseconds: 200));
        expect(find.byKey(const ValueKey('plugin-alert')), findsOneWidget);

        await tester.pump(PluginFeedbackOverlay.duration);
        await tester.pumpAndSettle();
        expect(find.byKey(const ValueKey('plugin-alert')), findsNothing);
      });
    }
  });

  group('editor do botão', () {
    ActionEditorArgs args(Map<String, String> initial, List<Map<String, String>> out,
            {bool remote = false}) =>
        ActionEditorArgs(
          initial: initial,
          onChanged: out.add,
          suggestLabel: (_) => fail('não sugere rótulo: o título é do plugin'),
          suggestIcon: (_) => fail('não sugere ícone: a imagem é do plugin'),
          remote: remote,
        );

    Future<void> pumpEditor(WidgetTester tester, ActionEditorArgs a) async {
      tester.view.physicalSize = const Size(800, 1400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(MaterialApp(
          home: Scaffold(body: SingleChildScrollView(child: PluginActionEditor(args: a)))));
      await tester.pump();
      await tester.pump();
    }

    testWidgets('mostra as ações que cabem num botão e grava a escolha', (tester) async {
      final out = <Map<String, String>>[];
      await pumpEditor(tester, args({'plugin': 'com.example.counter'}, out));

      expect(find.text('Contar'), findsOneWidget);
      expect(find.text('Soma um a cada toque'), findsOneWidget);
      expect(find.text('Só dial'), findsNothing);
      expect(find.text('Escondida'), findsNothing);
      expect(out, isEmpty, reason: 'abrir não muda o botão');

      await tester.tap(find.text('Com ajustes'));
      await tester.pump();
      expect(out.single,
          {'plugin': 'com.example.counter', 'action': 'com.example.counter.settings'});
      expect(find.textContaining('Salve o botão para abri-la'), findsOneWidget);
    });

    testWidgets('plugin desinstalado fica salvo, com aviso', (tester) async {
      final out = <Map<String, String>>[];
      await pumpEditor(tester, args({'plugin': 'com.sumiu', 'action': 'com.sumiu.a'}, out));
      expect(find.textContaining('não está instalado'), findsOneWidget);
      expect(find.text('com.sumiu (salvo)'), findsOneWidget);
      expect(out, isEmpty);
    });

    testWidgets('no celular, salvar rótulo não mexe na ação de plugin', (tester) async {
      tester.view.physicalSize = const Size(500, 1600);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      final original = _button(
          label: 'Antes', longPress: _pluginAction('com.example.counter.settings'));
      DeckButton? saved;
      await tester.pumpWidget(MaterialApp(
          home: Scaffold(
              body: ButtonPropertyPanel(button: original, onSave: (b) => saved = b))));
      await tester.pump(const Duration(milliseconds: 500));

      expect(find.textContaining('só são criadas ou trocadas no editor do PC'), findsNWidgets(2));
      expect(find.byType(PluginActionEditor), findsNothing);

      await tester.enterText(find.widgetWithText(TextField, 'Rótulo'), 'Depois');
      await tester.tap(find.text('Salvar'));
      expect(saved!.label, 'Depois');
      expect(saved!.action!.toJson(), original.action!.toJson());
      expect(saved!.longPressAction!.toJson(), original.longPressAction!.toJson());
    });
  });

  group('tela de plugins', () {
    Future<void> open(WidgetTester tester,
        {bool configurator = true, Future<List<int>?> Function()? pick}) async {
      tester.view.physicalSize = const Size(1000, 1400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(
          MaterialApp(home: PluginsPage(configurator: configurator, pickFile: pick)));
      await tester.pump();
      await tester.pump();
    }

    Future<void> close(WidgetTester tester) => tester.pumpWidget(const SizedBox());

    testWidgets('fora do configurador do PC não há o que fazer', (tester) async {
      await open(tester, configurator: false);
      expect(find.textContaining('configurador do PC'), findsOneWidget);
      expect(find.byType(Switch), findsNothing);
      verifyNever(() => client.getJson(any()));
    });

    testWidgets('ligar pede confirmação com o aviso; cancelar não liga', (tester) async {
      when(() => client.getJson('/api/plugins'))
          .thenAnswer((_) async => _overview(enabled: false, plugins: []));
      when(() => client.putJson(any(), any())).thenAnswer((_) async => null);
      await open(tester);

      await tester.tap(find.byType(Switch));
      await tester.pumpAndSettle();
      expect(find.textContaining('todas as permissões'), findsWidgets);
      expect(find.textContaining('não há promessa de compatibilidade'), findsOneWidget);
      expect(find.textContaining('Marketplace não têm suporte'), findsOneWidget);
      await tester.tap(find.text('Cancelar'));
      await tester.pumpAndSettle();
      verifyNever(() => client.putJson(any(), any()));

      await tester.tap(find.byType(Switch));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Ativar plugins'));
      await tester.pumpAndSettle();
      verify(() => client.putJson('/api/plugins/settings', {'enabled': true})).called(1);
      await close(tester);
    });

    testWidgets('lista o plugin e confirma antes de desinstalar', (tester) async {
      when(() => client.deleteJson(any())).thenAnswer((_) async => null);
      await open(tester);

      expect(find.text('Contador de teste'), findsOneWidget);
      expect(find.text('Versão 1.0.0.0 · DroidDeck'), findsOneWidget);
      expect(find.text('Rodando'), findsOneWidget);
      expect(find.text('Usa o Node.js 24 ou mais novo.'), findsOneWidget);
      expect(find.text('Node.js 24.1.0 encontrado no PC.'), findsOneWidget);

      await tester.tap(find.text('Desinstalar'));
      await tester.pumpAndSettle();
      expect(find.textContaining('são apagadas'), findsOneWidget);
      verifyNever(() => client.deleteJson(any()));
      await tester.tap(find.widgetWithText(FilledButton, 'Desinstalar'));
      await tester.pumpAndSettle();
      verify(() => client.deleteJson('/api/plugins/com.example.counter')).called(1);
      await close(tester);
    });

    testWidgets('instala um perfil que vem com o plugin', (tester) async {
      when(() => client.getJson('/api/plugins')).thenAnswer((_) async => _overview(plugins: [
            {
              ..._pluginJson(),
              'profiles': [
                {'name': 'profiles/Principal', 'installed': false, 'requested': true},
                {'name': 'profiles/Outro', 'installed': true, 'requested': false},
              ],
            }
          ]));
      when(() => client.postJson(any(), any())).thenAnswer((_) async => {'profileId': 'x'});
      await open(tester);
      expect(find.text('O plugin pediu para abrir este perfil.'), findsOneWidget);
      expect(find.text('Instalado'), findsOneWidget);

      await tester.tap(find.text('Instalar perfil'));
      await tester.pumpAndSettle();
      verify(() => client.postJson(
          '/api/plugins/com.example.counter/profiles', {'name': 'profiles/Principal'})).called(1);
      await close(tester);
    });

    testWidgets('avisa quando falta o Node.js', (tester) async {
      when(() => client.getJson('/api/plugins'))
          .thenAnswer((_) async => _overview(node: {'found': false}));
      await open(tester);
      expect(find.textContaining('que o PC não tem'), findsOneWidget);
      await close(tester);
    });

    testWidgets('instala o arquivo escolhido e mostra a recusa do PC', (tester) async {
      when(() => client.installPlugin(any())).thenAnswer((_) async => _pluginJson());
      await open(tester, pick: () async => [1, 2, 3]);
      await tester.tap(find.text('Instalar de um arquivo'));
      await tester.pumpAndSettle();
      verify(() => client.installPlugin([1, 2, 3])).called(1);
      expect(find.text('Plugin "Contador de teste" instalado.'), findsOneWidget);

      final request = RequestOptions(path: '/api/plugins');
      when(() => client.installPlugin(any())).thenThrow(DioException(
          requestOptions: request,
          response: Response(
              requestOptions: request, statusCode: 400, data: {'error': 'Pacote recusado'})));
      await tester.tap(find.text('Instalar de um arquivo'));
      await tester.pumpAndSettle();
      expect(find.text('Pacote recusado'), findsOneWidget);
      await close(tester);
    });

    testWidgets('mostra os logs', (tester) async {
      when(() => client.getJson('/api/plugins/com.example.counter/logs'))
          .thenAnswer((_) async => {
                'lines': ['linha do host'],
                'pluginLog': <String>[],
              });
      await open(tester);
      await tester.tap(find.text('Logs'));
      await tester.pumpAndSettle();
      expect(find.text('linha do host'), findsOneWidget);
      expect(find.text('Nada ainda.'), findsOneWidget);
      await close(tester);
    });
  });
}
