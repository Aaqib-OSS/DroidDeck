import 'package:droiddeck/src/config/integrations_page.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

Future<void> _open(WidgetTester tester, {required bool configurator}) async {
  tester.view.physicalSize = const Size(800, 2000);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  await tester.pumpWidget(MaterialApp(home: IntegrationsPage(configurator: configurator)));
  await tester.pump();
}

void main() {
  testWidgets('plugins ficam recolhidos em Avançado, no configurador do PC', (tester) async {
    await _open(tester, configurator: true);

    expect(find.byType(ExpansionTile), findsOneWidget);
    expect(find.byIcon(Icons.widgets_outlined), findsNothing);
    await tester.tap(find.byType(ExpansionTile));
    await tester.pumpAndSettle();
    expect(find.byIcon(Icons.widgets_outlined), findsOneWidget);
  });

  testWidgets('no celular não há área Avançado', (tester) async {
    await _open(tester, configurator: false);

    expect(find.byType(ExpansionTile), findsNothing);
  });
}
