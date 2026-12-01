import 'dart:convert';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/plugins/plugin_action_editor.dart';
import 'package:droiddeck/src/plugins/plugin_hold.dart';
import 'package:droiddeck/src/plugins/plugin_inspector_dialog.dart';
import 'package:droiddeck/src/plugins/plugin_models.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:droiddeck/src/stream_deck/actions/action_catalog.dart';
import 'package:droiddeck/src/stream_deck/actions/action_schema.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/action_editor.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/multi_action_editor.dart';
import 'package:droiddeck/src/stream_deck/widgets/dynamic_deck_button.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:get_it/get_it.dart';
import 'package:mocktail/mocktail.dart';
import 'package:shared_preferences/shared_preferences.dart';

class _Client extends Mock implements DroidDeckClient {}

/// O hub de mentira: anota o que o app pediu para segurar.
class _Hub extends SignalRService {
  final calls = <String>[];
  bool connected = true;

  bool _record(String call) {
    if (!connected) return false;
    calls.add(call);
    return true;
  }

  @override
  bool holdPlugin(String buttonId) => _record('hold $buttonId');

  @override
  bool keepPlugin(String buttonId) => _record('keep $buttonId');

  @override
  bool releasePlugin(String buttonId) => _record('release $buttonId');
}

DeckAction _plugin() => DeckAction(
    type: 'plugin',
    parameters: {'plugin': 'com.example.counter', 'action': 'com.example.counter.increment'});

DeckButton _button({
  String id = 'b1',
  DeckAction? action,
  DeckAction? longPress,
  DeckAction? doubleTap,
  bool toggle = false,
  DeckAction? activeAction,
}) =>
    DeckButton(
      id: id,
      row: 0,
      column: 0,
      action: action ?? _plugin(),
      longPressAction: longPress,
      doubleTapAction: doubleTap,
      toggle: toggle,
      activeAction: activeAction,
    );

Map<String, dynamic> _overview() => {
      'enabled': true,
      'node': {'found': true, 'version': '24.1.0'},
      'plugins': [
        {
          'id': 'com.example.counter',
          'name': 'Contador de teste',
          'runtime': 'node',
          'enabled': true,
          'status': 'running',
          'actions': [
            {'id': 'com.example.counter.increment', 'name': 'Contar', 'states': 1},
            {
              'id': 'com.example.counter.switch',
              'name': 'Chave',
              'states': 2,
              'stateNames': ['Desligar', ''],
              'hasPropertyInspector': true,
            },
            {'id': 'com.example.counter.only', 'name': 'Só em tecla', 'supportedInMultiActions': false},
          ],
        },
      ],
    };

void main() {
  late _Hub hub;
  late _Client client;

  setUp(() {
    SharedPreferences.setMockInitialValues({});
    hub = _Hub();
    client = _Client();
    GetIt.I.registerSingleton<SignalRService>(hub);
    GetIt.I.registerSingleton<DroidDeckClient>(client);
    when(() => client.getActionSchema()).thenAnswer((_) async => <Map<String, dynamic>>[]);
    when(() => client.getActionState(any())).thenAnswer((_) async => null);
    when(() => client.getJson('/api/plugins')).thenAnswer((_) async => _overview());
    hub.plugins.applyState({'enabled': true, 'hold': true, 'buttons': <String, dynamic>{}});
  });

  tearDown(GetIt.I.reset);

  group('segurar', () {
    var taps = 0;
    var longPresses = 0;
    setUp(() {
      taps = 0;
      longPresses = 0;
    });

    Future<void> pump(WidgetTester tester, DeckButton button, {bool live = true}) async {
      await tester.pumpWidget(MaterialApp(
        home: Center(
          child: SizedBox.square(
            dimension: 120,
            child: DynamicDeckButton(
              button: button,
              liveKeys: live,
              onTap: () => taps++,
              onLongPress: () => longPresses++,
            ),
          ),
        ),
      ));
      await tester.pump();
    }

    final tile = find.byType(DynamicDeckButton);

    testWidgets('aperta quando o dedo encosta e solta quando sai', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      expect(hub.calls, ['hold b1']);
      // Bem além do toque longo: continua apertada, e o PC é avisado de tempos em tempos.
      await tester.pump(const Duration(seconds: 7));
      expect(hub.calls, ['hold b1', 'keep b1', 'keep b1']);
      await finger.up();
      await tester.pump(const Duration(seconds: 7));
      expect(hub.calls, ['hold b1', 'keep b1', 'keep b1', 'release b1']);
      expect(taps, 0);
      expect(longPresses, 0);
    });

    testWidgets('toque rápido aperta e solta uma vez só', (tester) async {
      await pump(tester, _button());
      await tester.tap(tile);
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'release b1']);
      expect(taps, 0);
    });

    testWidgets('arrastar logo que encosta (trocar de página) não aperta', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await finger.moveBy(const Offset(40, 0));
      await tester.pump(const Duration(milliseconds: 200));
      await finger.up();
      expect(hub.calls, isEmpty);
      expect(taps, 0);
    });

    testWidgets('depois de apertada, mexer o dedo não solta', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      await finger.moveBy(const Offset(40, 0));
      await tester.pump();
      expect(hub.calls, ['hold b1']);
      await finger.up();
      expect(hub.calls, ['hold b1', 'release b1']);
    });

    testWidgets('gesto cancelado solta', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      await finger.cancel();
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'release b1']);
      expect(taps, 0);
    });

    testWidgets('um segundo dedo no mesmo botão não conta', (tester) async {
      await pump(tester, _button());
      final first = await tester.startGesture(tester.getCenter(tile), pointer: 1);
      await tester.pump(const Duration(milliseconds: 120));
      final second = await tester.startGesture(tester.getCenter(tile), pointer: 2);
      await second.up();
      await tester.pump();
      expect(hub.calls, ['hold b1']);
      await first.up();
      expect(hub.calls, ['hold b1', 'release b1']);
    });

    testWidgets('botão que sai da tela (outro perfil) é solto', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      await tester.pumpWidget(const SizedBox());
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'release b1']);
      await finger.up();
    });

    testWidgets('outro botão no mesmo lugar solta o anterior', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      await pump(tester, _button(id: 'b2'));
      expect(hub.calls, ['hold b1', 'release b1']);
      await finger.up();
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'release b1']);
      expect(taps, 0);
    });

    testWidgets('o app indo para o fundo solta', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      await tester.pump();
      expect(hub.calls, ['hold b1', 'release b1']);
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await finger.up();
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'release b1']);
      expect(taps, 0);
    });

    testWidgets('a conexão que cai no meio não perde o soltar nem vira toque', (tester) async {
      await pump(tester, _button());
      final finger = await tester.startGesture(tester.getCenter(tile));
      await tester.pump(const Duration(milliseconds: 120));
      hub.plugins.clear();
      await tester.pump();
      await finger.up();
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'release b1']);
      expect(taps, 0);
    });

    testWidgets('sem o hub, vira um toque pelo caminho normal', (tester) async {
      hub.connected = false;
      await pump(tester, _button());
      await tester.tap(tile);
      await tester.pump();
      expect(taps, 1);
    });

    testWidgets('PC antigo (sem "hold"): o toque vai pelo /press', (tester) async {
      hub.plugins.applyState({'enabled': true, 'buttons': <String, dynamic>{}});
      await pump(tester, _button());
      await tester.tap(tile);
      await tester.pump(const Duration(milliseconds: 200));
      expect(hub.calls, isEmpty);
      expect(taps, 1);
    });

    testWidgets('o PC passa a saber segurar sem recarregar o deck', (tester) async {
      hub.plugins.clear();
      await pump(tester, _button());
      hub.plugins.applyState({'enabled': true, 'hold': true, 'buttons': <String, dynamic>{}});
      await tester.pump();
      await tester.tap(tile);
      await tester.pump();
      expect(hub.calls, ['hold b1', 'release b1']);
    });

    testWidgets('com toque longo, o botão não é segurado: toque e toque longo como antes',
        (tester) async {
      await pump(tester, _button(longPress: DeckAction(type: 'media')));
      await tester.tap(tile);
      await tester.pump(const Duration(milliseconds: 200));
      await tester.longPress(tile);
      await tester.pump(const Duration(milliseconds: 200));
      expect(hub.calls, isEmpty);
      expect(taps, 1);
      expect(longPresses, 1);
    });

    testWidgets('no modo de edição nada é segurado', (tester) async {
      await pump(tester, _button(), live: false);
      await tester.tap(tile);
      await tester.pump(const Duration(milliseconds: 200));
      expect(hub.calls, isEmpty);
      expect(taps, 1);
    });

    test('a regra de quem pode ser segurado é a mesma do PC', () {
      expect(canHoldPlugin(_button()), isTrue);
      expect(canHoldPlugin(_button(longPress: DeckAction(type: 'media'))), isFalse);
      expect(canHoldPlugin(_button(doubleTap: _plugin())), isFalse);
      expect(canHoldPlugin(_button(toggle: true)), isTrue);
      expect(canHoldPlugin(_button(toggle: true, activeAction: _plugin())), isTrue);
      expect(canHoldPlugin(_button(toggle: true, activeAction: DeckAction(type: 'media'))), isFalse);
      // A ação do estado ligado não vale num botão de um estado.
      expect(canHoldPlugin(_button(activeAction: DeckAction(type: 'media'))), isTrue);
      expect(canHoldPlugin(_button(action: DeckAction(type: 'media'))), isFalse);
    });

    test('o estado do PC diz se ele sabe segurar, e a queda esquece', () {
      expect(hub.plugins.holdSupported.value, isTrue);
      hub.plugins.clear();
      expect(hub.plugins.holdSupported.value, isFalse);
    });
  });

  group('segurar para testar no configurador', () {
    Future<void> pumpEditor(WidgetTester tester, {required bool holdable, bool remote = false}) async {
      tester.view.physicalSize = const Size(800, 1400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      const saved = SavedPluginAction(
          buttonId: 'b1',
          slot: 'tap',
          plugin: 'com.example.counter',
          action: 'com.example.counter.increment');
      await tester.pumpWidget(MaterialApp(
          home: Scaffold(
              body: SingleChildScrollView(
                  child: PluginActionEditor(
                      args: ActionEditorArgs(
        initial: _plugin().parameters,
        onChanged: (_) {},
        suggestLabel: (_) {},
        suggestIcon: (_) {},
        remote: remote,
        savedPlugin: saved,
        savedSlot: SavedSlot(buttonId: 'b1', slot: 'tap', action: _plugin(), holdable: holdable),
      ))))));
      await tester.pump();
      await tester.pump();
    }

    testWidgets('aperta enquanto o mouse está apertado', (tester) async {
      await pumpEditor(tester, holdable: true);
      final mouse = await tester.startGesture(tester.getCenter(find.byType(PluginHoldTestButton)));
      await tester.pump(const Duration(seconds: 4));
      expect(find.text('Tecla apertada'), findsOneWidget);
      expect(hub.calls, ['hold b1', 'keep b1']);
      await mouse.up();
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold b1', 'keep b1', 'release b1']);
    });

    testWidgets('só para botão que pode ser segurado, e só no PC', (tester) async {
      await pumpEditor(tester, holdable: false);
      expect(find.byType(PluginHoldTestButton), findsNothing);
      await tester.pumpWidget(const SizedBox());
      await pumpEditor(tester, holdable: true, remote: true);
      expect(find.byType(PluginHoldTestButton), findsNothing);
    });
  });

  group('plugin numa multi-ação', () {
    String steps(List<Object> list) => jsonEncode(list);

    Future<List<Map<String, String>>> pump(WidgetTester tester,
        {String initial = '[]', bool remote = false, SavedSlot? saved}) async {
      tester.view.physicalSize = const Size(800, 1600);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      final out = <Map<String, String>>[];
      await tester.pumpWidget(MaterialApp(
          home: Scaffold(
              body: SingleChildScrollView(
                  child: MultiActionEditor(
                      args: ActionEditorArgs(
        initial: {'steps': initial},
        onChanged: out.add,
        suggestLabel: (_) {},
        suggestIcon: (_) {},
        remote: remote,
        savedSlot: saved,
      ))))));
      await tester.pump();
      await tester.pump();
      return out;
    }

    Future<void> choose(WidgetTester tester, String field, String option) async {
      await tester.tap(find.text(field).last);
      await tester.pumpAndSettle();
      await tester.tap(find.text(option).last);
      await tester.pumpAndSettle();
    }

    Map<String, dynamic> only(List<Map<String, String>> out) =>
        (jsonDecode(out.last['steps']!) as List).single as Map<String, dynamic>;

    testWidgets('oferece as ações que o plugin aceita e grava passo, id e estado', (tester) async {
      ActionCatalog.instance.schemas.value = [
        ...ActionCatalog.instance.schemas.value,
        ActionSchema.fromJson({'type': 'plugin', 'title': 'Plugin (experimental)'}),
      ];
      final out = await pump(tester);
      await tester.tap(find.text('Adicionar passo'));
      await tester.pumpAndSettle();
      await choose(tester, 'Atalho', 'Plugin (experimental)');
      await choose(tester, 'Plugin', 'Contador de teste');

      await tester.tap(find.text('Ação do plugin').last);
      await tester.pumpAndSettle();
      expect(find.text('Só em tecla'), findsNothing);
      await tester.tap(find.text('Chave').last);
      await tester.pumpAndSettle();

      var step = only(out);
      expect(step['type'], 'plugin');
      final id = step['parameters']['instance'] as String;
      expect(id, matches(RegExp(r'^[a-z0-9]{10}$')));
      expect(step['parameters'], {
        'instance': id,
        'plugin': 'com.example.counter',
        'action': 'com.example.counter.switch',
        'state': '0',
      });
      // O nome que o plugin deu ao estado; sem nome, o número.
      await choose(tester, 'Desligar', 'Estado 2');
      step = only(out);
      expect(step['parameters']['state'], '1');
      expect(step['parameters']['instance'], id);

      await choose(tester, 'Chave', 'Contar');
      expect(only(out)['parameters'],
          {'instance': id, 'plugin': 'com.example.counter', 'action': 'com.example.counter.increment'});
    });

    testWidgets('passo salvo passa intacto e abre a tela de configuração dele', (tester) async {
      final json = steps([
        {
          'type': 'plugin',
          'parameters': {
            'plugin': 'com.example.counter',
            'action': 'com.example.counter.switch',
            'instance': 'abc',
            'state': '1',
          },
          'delayMs': 250,
        }
      ]);
      final out = await pump(tester,
          initial: json,
          saved: SavedSlot(
              buttonId: 'b1',
              slot: 'tap',
              action: DeckAction(type: 'multi', parameters: {'steps': json})));
      expect(out.last['steps'], json);
      expect(find.text('Configurar ação'), findsOneWidget);
    });

    testWidgets('passo ainda não salvo pede para salvar', (tester) async {
      await pump(tester,
          initial: steps([
            {
              'type': 'plugin',
              'parameters': {
                'plugin': 'com.example.counter',
                'action': 'com.example.counter.switch',
                'instance': 'novo',
              },
              'delayMs': 0,
            }
          ]),
          saved: const SavedSlot(buttonId: 'b1', slot: 'tap'));
      expect(find.text('Configurar ação'), findsNothing);
      expect(find.textContaining('Salve o botão para abri-la'), findsOneWidget);
    });

    testWidgets('no celular não há passo de plugin', (tester) async {
      await pump(tester, remote: true);
      await tester.tap(find.text('Adicionar passo'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Mutar app').last);
      await tester.pumpAndSettle();
      expect(find.text('Plugin (experimental)'), findsNothing);
    });

    test('o gesto do passo, para a tela de configuração', () {
      final saved = SavedSlot(
          buttonId: 'b1',
          slot: 'longPress',
          action: DeckAction(type: 'multi', parameters: {
            'steps': steps([
              {'type': 'plugin', 'parameters': {'plugin': 'p', 'action': 'a', 'instance': 'x'}},
              {'type': 'plugin', 'parameters': {'plugin': 'p', 'action': 'a', 'instance': 'rep'}},
              {'type': 'plugin', 'parameters': {'plugin': 'p', 'action': 'a', 'instance': 'rep'}},
            ])
          }));
      expect(SavedPluginAction.ofStep(saved, 'x', 'p', 'a')!.slot, 'longPress:i-x');
      expect(SavedPluginAction.ofStep(saved, 'x', 'p', 'outra'), isNull);
      expect(SavedPluginAction.ofStep(saved, 'rep', 'p', 'a'), isNull);
      expect(SavedPluginAction.ofStep(saved, null, 'p', 'a'), isNull);
    });

    test('o botão com passo de plugin mostra o ok/alerta', () {
      final multi = DeckAction(type: 'multi', parameters: {
        'steps': '[{"type":"plugin","parameters":{}}]'
      });
      expect(usesPlugin(_button(action: multi)), isTrue);
      expect(
          usesPlugin(_button(
              action: DeckAction(type: 'multi', parameters: {'steps': 'quebrado'}))),
          isFalse);
    });
  });
}
