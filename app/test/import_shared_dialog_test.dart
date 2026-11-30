import 'package:droiddeck/src/stream_deck/widgets/share_profile_dialog.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

const _script = {
  'label': 'Volume',
  'row': 0,
  'column': 1,
  'gesture': 'longPress',
  'type': 'script',
  'detail': 'script=calc.exe',
};

/// Abre o diálogo e devolve onde a resposta dele vai cair.
Future<List<bool?>> _open(WidgetTester tester,
    {required List<Map<String, dynamic>> privileged, bool canKeep = true}) async {
  final result = <bool?>[];
  await tester.pumpWidget(MaterialApp(
    home: Scaffold(
      body: Builder(
        builder: (context) => TextButton(
          onPressed: () async => result.add(await showDialog<bool>(
              context: context,
              builder: (_) => ImportSharedDialog(privileged: privileged, canKeep: canKeep))),
          child: const Text('abrir'),
        ),
      ),
    ),
  ));
  await tester.tap(find.text('abrir'));
  await tester.pumpAndSettle();
  return result;
}

Future<void> _tapImport(WidgetTester tester) async {
  await tester.tap(find.byType(FilledButton));
  await tester.pumpAndSettle();
}

void main() {
  testWidgets('sem ação que executa algo, não há aviso nem opção', (tester) async {
    final result = await _open(tester, privileged: const []);

    expect(find.byType(CheckboxListTile), findsNothing);
    await _tapImport(tester);
    expect(result, [false]);
  });

  testWidgets('mostra o que roda e, sem marcar, não mantém', (tester) async {
    final result = await _open(tester, privileged: const [_script]);

    expect(find.textContaining('Volume · '), findsOneWidget);
    expect(find.text('script=calc.exe'), findsOneWidget);
    expect(tester.widget<CheckboxListTile>(find.byType(CheckboxListTile)).value, isFalse);
    await _tapImport(tester);
    expect(result, [false]);
  });

  testWidgets('marcando, mantém', (tester) async {
    final result = await _open(tester, privileged: const [_script]);

    await tester.tap(find.byType(CheckboxListTile));
    await tester.pumpAndSettle();
    await _tapImport(tester);
    expect(result, [true]);
  });

  testWidgets('fora do PC não há como manter', (tester) async {
    final result = await _open(tester, privileged: const [_script], canKeep: false);

    expect(find.text('script=calc.exe'), findsOneWidget);
    expect(find.byType(CheckboxListTile), findsNothing);
    await _tapImport(tester);
    expect(result, [false]);
  });

  testWidgets('cancelar não importa', (tester) async {
    final result = await _open(tester, privileged: const [_script]);

    await tester.tap(find.byType(TextButton).last);
    await tester.pumpAndSettle();
    expect(result, [null]);
  });

  testWidgets('lista grande cabe numa tela pequena', (tester) async {
    tester.view.physicalSize = const Size(360, 560);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.reset);

    await _open(tester, privileged: [
      for (var i = 0; i < 20; i++) {..._script, 'label': '', 'row': i, 'detail': 'script=${'x' * 200}'}
    ]);

    expect(tester.takeException(), isNull);
  });
}
