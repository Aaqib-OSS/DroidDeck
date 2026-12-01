import 'dart:async';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/plugins/plugin_action_editor.dart';
import 'package:droiddeck/src/plugins/plugin_inspector_dialog.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/action_editor.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:get_it/get_it.dart';
import 'package:mocktail/mocktail.dart';

class _Client extends Mock implements DroidDeckClient {}

const _target = SavedPluginAction(
    buttonId: 'b1', slot: 'tap', plugin: 'com.example.counter', action: 'com.example.counter.settings');

const _url = 'http://127.0.0.1:51000/pi/ABCDEF/ui/pi.html';

Map<String, dynamic> _overview() => {
      'experimental': true,
      'enabled': true,
      'node': {'found': true, 'version': '24.1.0'},
      'plugins': [
        {
          'id': 'com.example.counter',
          'name': 'Contador',
          'enabled': true,
          'status': 'running',
          'actions': [
            {
              'id': 'com.example.counter.settings',
              'name': 'Com ajustes',
              'supported': true,
              'hasPropertyInspector': true,
              'listed': true,
            },
          ],
        },
      ],
    };

void main() {
  late _Client client;

  setUp(() {
    client = _Client();
    GetIt.I.registerSingleton<DroidDeckClient>(client);
    when(() => client.getJson('/api/plugins')).thenAnswer((_) async => _overview());
    when(() => client.getJson(any(that: startsWith('/api/plugins/inspector/'))))
        .thenAnswer((_) async => null);
    when(() => client.deleteJson(any())).thenAnswer((_) async => null);
    when(() => client.postJson('/api/plugins/inspector', any()))
        .thenAnswer((_) async => {'id': 's1', 'url': _url});
  });

  tearDown(() => GetIt.I.reset());

  test('só o endereço do servidor das telas vira iframe', () {
    bool ok(String url) => PluginInspectorDialog.isInspectorUrl(url, configuratorPort: 4787);
    expect(ok(_url), isTrue);
    for (final bad in [
      'http://127.0.0.1:4787/pi/AB/ui/pi.html',
      'http://localhost:51000/pi/AB/ui/pi.html',
      'http://evil.example:51000/pi/AB/ui/pi.html',
      'http://127.0.0.1@evil.example/pi/AB/x.html',
      'https://127.0.0.1:51000/pi/AB/ui/pi.html',
      'http://127.0.0.1:51000/ui/pi.html',
      'javascript:alert(1)',
      'data:text/html,x',
    ]) {
      expect(ok(bad), isFalse, reason: bad);
    }
  });

  test('a ação salva só vale para uma ação de plugin de um botão que existe', () {
    final saved = DeckAction(type: 'plugin', parameters: {'plugin': 'p', 'action': 'a'});
    expect(SavedPluginAction.of('b1', 'longPress', saved)!.slot, 'longPress');
    expect(SavedPluginAction.of('', 'tap', saved), isNull);
    expect(SavedPluginAction.of('b1', 'tap', null), isNull);
    expect(SavedPluginAction.of('b1', 'tap', DeckAction(type: 'hotkey', parameters: {})), isNull);
  });

  group('editor', () {
    Future<void> pumpEditor(WidgetTester tester,
        {bool remote = false, SavedPluginAction? saved}) async {
      tester.view.physicalSize = const Size(800, 1400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(MaterialApp(
          home: Scaffold(
              body: SingleChildScrollView(
                  child: PluginActionEditor(
                      args: ActionEditorArgs(
        initial: const {'plugin': 'com.example.counter', 'action': 'com.example.counter.settings'},
        onChanged: (_) {},
        suggestLabel: (_) {},
        suggestIcon: (_) {},
        remote: remote,
        savedPlugin: saved,
      ))))));
      await tester.pump();
      await tester.pump();
    }

    testWidgets('botão ainda não salvo: explica em vez de oferecer', (tester) async {
      await pumpEditor(tester);
      expect(find.text('Configurar ação'), findsNothing);
      expect(find.textContaining('Salve o botão para abri-la'), findsOneWidget);
    });

    testWidgets('salvo com outra ação: ainda precisa salvar', (tester) async {
      await pumpEditor(tester,
          saved: const SavedPluginAction(
              buttonId: 'b1', slot: 'tap', plugin: 'com.example.counter', action: 'outra'));
      expect(find.text('Configurar ação'), findsNothing);
    });

    testWidgets('salvo: oferece a tela', (tester) async {
      await pumpEditor(tester, saved: _target);
      expect(find.text('Configurar ação'), findsOneWidget);
    });

    testWidgets('fora do PC não há como abrir', (tester) async {
      await pumpEditor(tester, remote: true, saved: _target);
      expect(find.text('Configurar ação'), findsNothing);
      expect(find.textContaining('só abre no configurador do PC'), findsOneWidget);
    });
  });

  group('janela', () {
    final frames = <String>[];
    VoidCallback? left;

    Widget frame(String url, {required VoidCallback onLeftPage}) {
      frames.add(url);
      left = onLeftPage;
      return const Text('iframe');
    }

    Future<void> open(WidgetTester tester) async {
      frames.clear();
      left = null;
      await tester.pumpWidget(MaterialApp(
          home: Builder(
              builder: (context) => TextButton(
                  onPressed: () => showDialog<void>(
                      context: context,
                      builder: (_) => PluginInspectorDialog(
                          target: _target, title: 'Contador', frameBuilder: frame)),
                  child: const Text('abrir')))));
      await tester.tap(find.text('abrir'));
      await tester.pump();
      await tester.pump(const Duration(milliseconds: 500));
    }

    Future<void> close(WidgetTester tester) async {
      await tester.tap(find.byIcon(Icons.close));
      await tester.pumpAndSettle();
    }

    testWidgets('abre a sessão do botão salvo e a encerra ao fechar', (tester) async {
      await open(tester);
      expect(frames.last, _url);
      final body = verify(() => client.postJson('/api/plugins/inspector', captureAny())).captured.single;
      expect(body, {
        'buttonId': 'b1',
        'slot': 'tap',
        'plugin': 'com.example.counter',
        'action': 'com.example.counter.settings',
      });
      verifyNever(() => client.deleteJson(any()));

      await close(tester);

      verify(() => client.deleteJson('/api/plugins/inspector/s1')).called(1);
    });

    testWidgets('a tela saiu da página do plugin: some e a sessão acaba', (tester) async {
      await open(tester);
      left!();
      await tester.pump();

      expect(find.text('iframe'), findsNothing);
      expect(find.textContaining('tentou ir para outra página'), findsOneWidget);
      verify(() => client.deleteJson('/api/plugins/inspector/s1')).called(1);
      await close(tester);
      verifyNever(() => client.deleteJson(any()));
    });

    testWidgets('o PC encerrou a sessão: avisa', (tester) async {
      when(() => client.getJson('/api/plugins/inspector/s1')).thenThrow(DioException(
          requestOptions: RequestOptions(),
          response: Response(requestOptions: RequestOptions(), statusCode: 404)));
      await open(tester);

      await tester.pump(const Duration(seconds: 4));

      expect(find.text('iframe'), findsNothing);
      expect(find.textContaining('foi encerrada'), findsOneWidget);
      await close(tester);
    });

    testWidgets('endereço estranho não vira iframe', (tester) async {
      when(() => client.postJson('/api/plugins/inspector', any()))
          .thenAnswer((_) async => {'id': 's2', 'url': 'https://evil.example/pi/x.html'});
      await open(tester);

      expect(frames, isEmpty);
      verify(() => client.deleteJson('/api/plugins/inspector/s2')).called(1);
      await close(tester);
    });

    testWidgets('mostra o motivo que o PC deu', (tester) async {
      when(() => client.postJson('/api/plugins/inspector', any())).thenThrow(DioException(
          requestOptions: RequestOptions(),
          response: Response(
              requestOptions: RequestOptions(), statusCode: 429, data: {'error': 'telas demais'})));
      await open(tester);

      expect(find.text('telas demais'), findsOneWidget);
      await close(tester);
    });

    testWidgets('fechada antes de o PC responder: a sessão não fica aberta', (tester) async {
      final answer = Completer<dynamic>();
      when(() => client.postJson('/api/plugins/inspector', any())).thenAnswer((_) => answer.future);
      await open(tester);
      await tester.tap(find.byIcon(Icons.close));
      await tester.pump();
      await tester.pump(const Duration(seconds: 1));

      answer.complete({'id': 's3', 'url': _url});
      await tester.pump();

      verify(() => client.deleteJson('/api/plugins/inspector/s3')).called(1);
    });
  });
}
