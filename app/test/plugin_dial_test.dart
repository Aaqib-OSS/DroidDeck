import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/plugins/plugin_action_editor.dart';
import 'package:droiddeck/src/plugins/plugin_dial.dart';
import 'package:droiddeck/src/plugins/plugin_dial_strip.dart';
import 'package:droiddeck/src/plugins/plugin_inspector_dialog.dart';
import 'package:droiddeck/src/plugins/plugin_models.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/action_editor.dart';
import 'package:droiddeck/src/stream_deck/widgets/button_property_panel.dart';
import 'package:droiddeck/src/stream_deck/widgets/dynamic_deck_button.dart';
import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:get_it/get_it.dart';
import 'package:mocktail/mocktail.dart';
import 'package:shared_preferences/shared_preferences.dart';

class _Client extends Mock implements DroidDeckClient {}

/// O hub de mentira: anota o que o app pediu.
class _Hub extends SignalRService {
  final calls = <String>[];
  bool connected = true;

  bool _record(String call) {
    if (!connected) return false;
    calls.add(call);
    return true;
  }

  @override
  bool holdPlugin(String buttonId) => _record('hold');

  @override
  bool keepPlugin(String buttonId) => _record('keep');

  @override
  bool releasePlugin(String buttonId) => _record('release');

  @override
  bool rotatePlugin(String buttonId, int ticks) => _record('rotate $ticks');

  @override
  bool touchPlugin(String buttonId, int x, int y, bool hold) =>
      _record('touch $x,$y ${hold ? 'long' : 'tap'}');

  int get ticks => calls
      .where((c) => c.startsWith('rotate'))
      .fold(0, (sum, c) => sum + int.parse(c.split(' ')[1]));
}

DeckAction _action({bool dial = true}) => DeckAction(type: 'plugin', parameters: {
      'plugin': 'com.example.counter',
      'action': 'com.example.counter.dial',
      if (dial) 'controller': 'Encoder',
    });

DeckButton _button({String? label, bool dial = true}) => DeckButton(
    id: 'd1', row: 0, column: 0, columnSpan: 2, rowSpan: 2, label: label, action: _action(dial: dial));

Map<String, dynamic> _item(String key, String type, List<int> r,
        [Map<String, dynamic> more = const {}]) =>
    {'key': key, 'type': type, 'x': r[0], 'y': r[1], 'width': r[2], 'height': r[3], ...more};

Map<String, dynamic> _look({String status = 'running', bool screen = true}) => {
      'plugin': 'com.example.counter',
      'action': 'com.example.counter.dial',
      'title': 'Volume',
      'state': 0,
      'status': status,
      if (screen)
        'dial': {
          'items': [
            _item('title', 'text', [16, 10, 136, 24], {'text': 'Volume', 'alignment': 'left'}),
            _item('value', 'text', [76, 40, 108, 32], {'text': '42%'}),
            _item('indicator', 'bar', [76, 74, 108, 12], {'value': 42, 'min': 0, 'max': 100}),
          ],
          'triggers': {'rotate': 'Ajustar', 'push': 'Mudo', 'touch': 'Mudo'},
        },
    };

void main() {
  late _Hub hub;
  late _Client client;
  var taps = 0;
  var edits = 0;

  setUp(() {
    SharedPreferences.setMockInitialValues({});
    hub = _Hub();
    client = _Client();
    taps = 0;
    edits = 0;
    GetIt.I.registerSingleton<SignalRService>(hub);
    GetIt.I.registerSingleton<DroidDeckClient>(client);
    when(() => client.getActionSchema()).thenAnswer((_) async => <Map<String, dynamic>>[]);
    when(() => client.getActionState(any())).thenAnswer((_) async => null);
    hub.plugins.applyState({
      'enabled': true,
      'hold': true,
      'dials': true,
      'buttons': {
        'd1': {'tap': _look()},
      },
    });
  });

  tearDown(GetIt.I.reset);

  Future<void> pump(WidgetTester tester,
      {bool live = true, Size size = const Size(200, 200), DeckButton? button}) async {
    await tester.pumpWidget(MaterialApp(
      home: Scaffold(
        body: Center(
          child: SizedBox.fromSize(
            size: size,
            child: DynamicDeckButton(
              button: button ?? _button(),
              liveKeys: live,
              onTap: () => taps++,
              onLongPress: () => edits++,
            ),
          ),
        ),
      ),
    ));
    await tester.pump();
  }

  final strip = find.byKey(const ValueKey('dial-strip'));
  final knob = find.byKey(const ValueKey('dial-knob'));
  final plus = find.byKey(const ValueKey('dial-plus'));
  final minus = find.byKey(const ValueKey('dial-minus'));

  group('modelo', () {
    test('um item fora da área ou de tipo desconhecido é ignorado', () {
      final look = PluginDialLook.fromJson({
        'items': [
          _item('ok', 'text', [0, 0, 200, 100]),
          _item('fora', 'text', [190, 0, 20, 10]),
          _item('negativo', 'text', [-1, 0, 20, 10]),
          _item('tipo', 'iframe', [0, 0, 10, 10]),
          'lixo',
          for (var i = 0; i < 40; i++) _item('k$i', 'bar', [0, 0, 10, 10]),
        ],
      })!;
      expect(look.items.first.key, 'ok');
      expect(look.items.length, lessThanOrEqualTo(24));
      expect(look.items.map((i) => i.key), isNot(contains('fora')));
      expect(look.items.map((i) => i.key), isNot(contains('negativo')));
      expect(look.items.map((i) => i.key), isNot(contains('tipo')));
    });

    test('cores e degradês: só o formato do PC', () {
      expect(dialColor('#ff0000'), const Color(0xFFFF0000));
      expect(dialColor('red'), isNull);
      expect(dialPaint('0:#ff0000,1:#00ff00')!.gradient, isNotNull);
      expect(dialPaint('0:url(x),1:#00ff00'), isNull);
    });

    test('botão dial: só a ação do toque, e pode ser segurado', () {
      expect(isDialButton(_button()), isTrue);
      expect(isDialButton(_button(dial: false)), isFalse);
      expect(canHoldPlugin(_button()), isTrue);
    });
  });

  group('gestos', () {
    testWidgets('tocar na tela manda a posição nela', (tester) async {
      await pump(tester);
      final box = tester.getRect(strip);
      await tester.tapAt(Offset(box.left + box.width * 0.75, box.top + box.height * 0.5));
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['touch 150,50 tap']);
    });

    testWidgets('segurar a tela é um toque longo', (tester) async {
      await pump(tester);
      await tester.longPress(strip);
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls.single, endsWith('long'));
      expect(edits, 0);
    });

    testWidgets('arrastar para cima gira no sentido horário; para baixo, o contrário',
        (tester) async {
      await pump(tester);
      await tester.drag(strip, const Offset(0, -100));
      await tester.pump(const Duration(milliseconds: 200));
      expect(hub.ticks, greaterThanOrEqualTo(4));
      hub.calls.clear();
      await tester.drag(strip, const Offset(0, 100));
      await tester.pump(const Duration(milliseconds: 200));
      expect(hub.ticks, lessThanOrEqualTo(-4));
      expect(hub.calls.where((c) => !c.startsWith('rotate')), isEmpty);
    });

    testWidgets('giros seguidos saem somados, um envio por intervalo', (tester) async {
      var sent = <int>[];
      final rotation = PluginDialRotation(
          send: (t) {
            sent.add(t);
            return true;
          },
          onFailed: () {});
      for (var i = 0; i < 10; i++) {
        rotation.add(1);
      }
      expect(sent, [1]);
      await tester.pump(PluginDialRotation.interval);
      expect(sent, [1, 9]);
      for (var i = 0; i < 100; i++) {
        rotation.add(1);
      }
      await tester.pump(PluginDialRotation.interval);
      expect(sent.last, PluginDialRotation.maxTicks);
      await tester.pump(PluginDialRotation.interval * 3);
      rotation.dispose();
    });

    testWidgets('arrastar na horizontal troca de página e não mexe no dial', (tester) async {
      final pages = PageController();
      await tester.pumpWidget(MaterialApp(
        home: Scaffold(
          body: PageView(controller: pages, children: [
            Center(
              child: SizedBox.square(
                dimension: 220,
                child: DynamicDeckButton(
                    button: _button(), liveKeys: true, onTap: () => taps++, onLongPress: () {}),
              ),
            ),
            const SizedBox(),
          ]),
        ),
      ));
      await tester.pump();
      for (final target in [strip, knob, plus]) {
        pages.jumpToPage(0);
        await tester.pump();
        await tester.timedDrag(target, const Offset(-600, 0), const Duration(milliseconds: 200));
        await tester.pumpAndSettle();
        expect(pages.page, 1, reason: '$target');
      }
      expect(hub.calls, isEmpty);
      expect(taps, 0);
    });

    testWidgets('− e +: um passo por toque; segurando, repete', (tester) async {
      await pump(tester);
      await tester.tap(plus);
      await tester.pump(const Duration(milliseconds: 100));
      await tester.tap(minus);
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['rotate 1', 'rotate -1']);

      hub.calls.clear();
      final finger = await tester.startGesture(tester.getCenter(plus));
      for (var i = 0; i < 20; i++) {
        await tester.pump(const Duration(milliseconds: 50));
      }
      await finger.up();
      await tester.pump(const Duration(milliseconds: 200));
      final held = hub.ticks;
      expect(held, greaterThanOrEqualTo(4));
      await tester.pump(const Duration(seconds: 1));
      expect(hub.ticks, held);
    });

    testWidgets('o botão do meio aperta ao encostar e solta ao sair', (tester) async {
      await pump(tester);
      final finger = await tester.startGesture(tester.getCenter(knob));
      await tester.pump(const Duration(milliseconds: 50));
      expect(hub.calls, isEmpty);
      await tester.pump(const Duration(milliseconds: 50));
      expect(hub.calls, ['hold']);
      await tester.pump(const Duration(seconds: 4));
      expect(hub.calls, ['hold', 'keep']);
      // Girar com o outro dedo enquanto aperta.
      await tester.tap(plus);
      await tester.pump(const Duration(milliseconds: 100));
      await finger.up();
      await tester.pump();
      expect(hub.calls, ['hold', 'keep', 'rotate 1', 'release']);
    });

    testWidgets('toque curto no meio aperta e solta; o botão que sai da tela solta',
        (tester) async {
      await pump(tester);
      await tester.tap(knob);
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['hold', 'release']);

      hub.calls.clear();
      await tester.startGesture(tester.getCenter(knob));
      await tester.pump(const Duration(milliseconds: 100));
      await tester.pumpWidget(const SizedBox());
      expect(hub.calls, ['hold', 'release']);
    });

    testWidgets('sem conexão, apertar vai pelo caminho normal e girar avisa', (tester) async {
      await pump(tester);
      hub.connected = false;
      await tester.tap(knob);
      await tester.pump(const Duration(milliseconds: 100));
      expect(taps, 1);
      await tester.tap(plus);
      await tester.pump(const Duration(milliseconds: 100));
      expect(find.byType(SnackBar), findsOneWidget);
      expect(taps, 1);
      await tester.pumpAndSettle(const Duration(seconds: 5));
    });

    testWidgets('teclado: setas giram, Enter segura, T toca', (tester) async {
      await pump(tester);
      // O clique dá o foco, como no navegador.
      await tester.tapAt(tester.getRect(find.byType(PluginDialButton)).topCenter + const Offset(0, 2));
      await tester.pump();
      await tester.pump(const Duration(milliseconds: 100));
      await tester.sendKeyEvent(LogicalKeyboardKey.arrowUp);
      await tester.pump(const Duration(milliseconds: 100));
      await tester.sendKeyEvent(LogicalKeyboardKey.arrowLeft);
      await tester.pump(const Duration(milliseconds: 100));
      await tester.sendKeyEvent(LogicalKeyboardKey.pageUp);
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['rotate 1', 'rotate -1', 'rotate 5']);

      hub.calls.clear();
      await tester.sendKeyDownEvent(LogicalKeyboardKey.enter);
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['hold']);
      await tester.sendKeyUpEvent(LogicalKeyboardKey.enter);
      await tester.pump();
      expect(hub.calls, ['hold', 'release']);

      hub.calls.clear();
      await tester.sendKeyEvent(LogicalKeyboardKey.keyT);
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['touch 100,50 tap']);
    });

    testWidgets('a roda do mouse gira um passo por clique', (tester) async {
      await pump(tester);
      final pointer = TestPointer(1, PointerDeviceKind.mouse)..hover(tester.getCenter(strip));
      await tester.sendEventToBinding(pointer.scroll(const Offset(0, -120)));
      await tester.pump(const Duration(milliseconds: 100));
      await tester.sendEventToBinding(pointer.scroll(const Offset(0, 100)));
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['rotate 1', 'rotate -1']);
    });

    testWidgets('leitor de tela: cada controle tem nome e funciona sem arrastar',
        (tester) async {
      final semantics = tester.ensureSemantics();
      await pump(tester);
      for (final label in [
        RegExp(r'Dial: Volume, 42%'),
        RegExp(r'Tocar na tela: Mudo'),
        RegExp(r'Apertar o dial: Mudo'),
        RegExp(r'Girar para a esquerda \(Ajustar\)'),
        RegExp(r'Girar para a direita \(Ajustar\)'),
      ]) {
        expect(find.bySemanticsLabel(label), findsOneWidget, reason: label.pattern);
      }
      tester.semantics.tap(find.semantics.byLabel(RegExp(r'Girar para a direita')));
      await tester.pump(const Duration(milliseconds: 100));
      tester.semantics.increase(find.semantics.byLabel(RegExp(r'Dial: Volume')));
      await tester.pump(const Duration(milliseconds: 100));
      tester.semantics.tap(find.semantics.byLabel(RegExp(r'Tocar na tela')));
      await tester.pump(const Duration(milliseconds: 100));
      expect(hub.calls, ['rotate 1', 'rotate 1', 'touch 100,50 tap']);
      semantics.dispose();
    });
  });

  group('desenho', () {
    testWidgets('mostra a tela do plugin; o rótulo do usuário vale mais que o título',
        (tester) async {
      await pump(tester, button: _button(label: 'Meu som'));
      expect(find.byType(PluginDialStrip), findsOneWidget);
      expect(find.text('42%'), findsOneWidget);
      expect(find.text('Meu som'), findsOneWidget);
      expect(find.text('Volume'), findsNothing);
    });

    testWidgets('plugin parado diz o porquê', (tester) async {
      hub.plugins.applyLook(
          {'buttonId': 'd1', 'slot': 'tap', 'look': _look(status: 'failed', screen: false)});
      await pump(tester);
      expect(find.byType(PluginDialStrip), findsNothing);
      expect(find.text('Falhou'), findsOneWidget);
    });

    for (final size in const [
      Size(96, 96),
      Size(200, 96),
      Size(200, 200),
      Size(96, 200),
      Size(420, 120),
      Size(64, 64),
    ]) {
      testWidgets('cabe num botão de ${size.width.toInt()}x${size.height.toInt()}',
          (tester) async {
        await pump(tester, size: size);
        expect(tester.takeException(), isNull);
        final tile = tester.getRect(find.byType(PluginDialButton));
        for (final f in [strip, knob, plus, minus]) {
          final r = tester.getRect(f);
          expect(tile.inflate(0.5).contains(r.topLeft), isTrue, reason: '$f $r $tile');
          expect(tile.inflate(0.5).contains(r.bottomRight - const Offset(0.1, 0.1)), isTrue,
              reason: '$f $r $tile');
        }
      });
    }

    testWidgets('no modo de edição o toque edita e nada vai ao PC', (tester) async {
      await pump(tester, live: false);
      await tester.tapAt(tester.getCenter(find.byType(PluginDialButton)));
      await tester.pump(const Duration(milliseconds: 300));
      await tester.drag(find.byType(PluginDialButton), const Offset(0, -80));
      await tester.pump(const Duration(milliseconds: 300));
      expect(taps, 1);
      expect(hub.calls, isEmpty);
    });

    testWidgets('num PC antigo o botão é uma tecla comum', (tester) async {
      hub.plugins.applyState({'enabled': true, 'hold': true, 'buttons': <String, dynamic>{}});
      await pump(tester);
      expect(find.byType(PluginDialButton), findsNothing);
    });
  });

  group('editor', () {
    Map<String, dynamic> overview() => {
          'enabled': true,
          'plugins': [
            {
              'id': 'com.example.counter',
              'name': 'Contador',
              'enabled': true,
              'status': 'running',
              'actions': [
                {'id': 'k', 'name': 'Só tecla'},
                {'id': 'both', 'name': 'Os dois', 'dial': true},
                {'id': 'd', 'name': 'Girador', 'supported': false, 'dial': true},
              ],
            },
          ],
        };

    Future<List<Map<String, String>>> editor(WidgetTester tester, String slot) async {
      when(() => client.getJson('/api/plugins')).thenAnswer((_) async => overview());
      final emitted = <Map<String, String>>[];
      await tester.pumpWidget(MaterialApp(
        home: Scaffold(
          body: SingleChildScrollView(
            child: PluginActionEditor(
              args: ActionEditorArgs(
                initial: const {'plugin': 'com.example.counter'},
                onChanged: emitted.add,
                suggestLabel: (_) {},
                suggestIcon: (_) {},
                remote: false,
                savedSlot: SavedSlot(buttonId: '', slot: slot),
              ),
            ),
          ),
        ),
      ));
      await tester.pumpAndSettle();
      return emitted;
    }

    testWidgets('no toque: ação só de dial vira dial; a que serve dos dois deixa escolher',
        (tester) async {
      final emitted = await editor(tester, 'tap');
      await tester.tap(find.text('Girador'));
      await tester.pump();
      expect(emitted.last['controller'], 'Encoder');

      await tester.tap(find.text('Só tecla'));
      await tester.pump();
      expect(emitted.last.containsKey('controller'), isFalse);

      await tester.tap(find.text('Os dois'));
      await tester.pump();
      expect(emitted.last.containsKey('controller'), isFalse);
      await tester.ensureVisible(find.text('Dial'));
      await tester.tap(find.text('Dial'));
      await tester.pump();
      expect(emitted.last['controller'], 'Encoder');
    });

    testWidgets('nos outros gestos não há dial', (tester) async {
      await editor(tester, 'longPress');
      expect(find.text('Girador'), findsNothing);
      expect(find.byType(SegmentedButton<bool>), findsNothing);
    });

    testWidgets('um dial salvo não leva toque longo, toque duplo nem dois estados',
        (tester) async {
      final saved = DeckButton(
        id: 'd1',
        row: 0,
        column: 0,
        action: _action(),
        longPressAction: DeckAction(type: 'media'),
        toggle: true,
        dynamicType: 'cpu_monitor',
      );
      DeckButton? result;
      final panel = GlobalKey<ButtonPropertyPanelState>();
      when(() => client.getJson('/api/plugins')).thenAnswer((_) async => overview());
      await tester.pumpWidget(MaterialApp(
        home: Scaffold(
          body: ButtonPropertyPanel(key: panel, button: saved, onSave: (b) => result = b),
        ),
      ));
      await tester.pump(const Duration(milliseconds: 500));
      await tester.tap(find.text('Salvar'));
      expect(result!.longPressAction, isNull);
      expect(result!.toggle, isFalse);
      expect(result!.dynamicType, isNull);
      expect(find.text('Toque longo e toque duplo'), findsNothing);
    });
  });
}
