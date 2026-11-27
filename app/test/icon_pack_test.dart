import 'dart:convert';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/stream_deck/icon_packs/icon_pack.dart';
import 'package:droiddeck/src/stream_deck/icon_packs/icon_pack_picker.dart';
import 'package:droiddeck/src/stream_deck/icon_packs/pack_icon_image.dart';
import 'package:droiddeck/src/stream_deck/icon_packs/paged_icons.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:mocktail/mocktail.dart';

class _MockClient extends Mock implements DroidDeckClient {}

/// Um PNG de verdade; [noise] deixa o arquivo grande (não comprime).
Future<Uint8List> _png(int width, int height, {bool noise = false}) async {
  final pixels = Uint8List(width * height * 4);
  var seed = 1;
  for (var i = 0; i < pixels.length; i++) {
    seed = (seed * 1103515245 + 12345) & 0x7fffffff;
    pixels[i] = i % 4 == 3 ? 255 : (noise ? seed >> 16 : 128);
  }
  final buffer = await ui.ImmutableBuffer.fromUint8List(pixels);
  final descriptor = ui.ImageDescriptor.raw(buffer,
      width: width, height: height, pixelFormat: ui.PixelFormat.rgba8888);
  final codec = await descriptor.instantiateCodec();
  final image = (await codec.getNextFrame()).image;
  final data = await image.toByteData(format: ui.ImageByteFormat.png);
  return data!.buffer.asUint8List();
}

/// GIF de 1×1 com [frames] quadros.
Uint8List _gif(int frames, {int padding = 0}) => Uint8List.fromList([
      ...ascii.encode('GIF89a'), 1, 0, 1, 0, 0x80, 0, 0, // tela 1×1
      0, 0, 0, 255, 255, 255, // paleta
      for (var i = 0; i < frames; i++) ...[
        0x21, 0xF9, 4, 0, 10, 0, 0, 0, // duração do quadro
        0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0,
      ],
      // Um comentário só para o arquivo ficar grande.
      if (padding > 0) ...[
        0x21, 0xFE,
        for (var left = padding; left > 0; left -= 255) ...[
          255, ...List.filled(255, 0x61),
        ],
        0,
      ],
      0x3B,
    ]);

Future<(int, int, Uint8List)> _decode(String base64) async {
  final bytes = base64Decode(base64);
  final codec = await ui.instantiateImageCodec(bytes);
  final image = (await codec.getNextFrame()).image;
  final pixels = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
  return (image.width, image.height, pixels!.buffer.asUint8List());
}

Map<String, dynamic> _page(int total, int offset, int limit, {String type = 'png'}) => {
      'total': total,
      'offset': offset,
      'items': [
        for (var i = offset; i < total && i < offset + limit; i++)
          {'index': i, 'name': 'icone $i', 'tags': <String>[], 'type': type},
      ],
    };

void main() {
  setUp(() => AppLanguage.choice.value = 'pt');

  test('resumo do pacote, com os ignorados', () {
    final pack = IconPack.fromJson({
      'id': 'a-0123abcd',
      'name': 'Pacote',
      'author': 'Autora',
      'hasLicense': true,
      'count': 10,
      'skipped': {'unsupported': 1, 'tooLarge': 2, 'unsafe': 3, 'invalid': 4},
    });

    expect(pack.author, 'Autora');
    expect(pack.hasLicense, isTrue);
    expect(pack.skipped, 10);
    expect(IconPack.fromJson({'id': 'b', 'name': 'B'}).skipped, 0);
  });

  group('páginas', () {
    test('pede só as páginas olhadas, uma vez cada', () async {
      final asked = <int>[];
      final icons = PagedIcons((offset, limit) async {
        asked.add(offset);
        return _page(5000, offset, limit);
      });

      expect(icons[0], isNull);
      expect(icons[1], isNull);
      await Future<void>.delayed(Duration.zero);
      expect(icons.total, 5000);
      expect(icons[99]!.index, 99);
      expect(icons[4321], isNull);
      await Future<void>.delayed(Duration.zero);

      expect(icons[4321]!.name, 'icone 4321');
      expect(asked, [0, 4300]);
    });

    test('página que falha não é pedida de novo sozinha', () async {
      var calls = 0;
      final icons = PagedIcons((offset, limit) async {
        if (++calls == 1) throw StateError('sem PC');
        return _page(3, offset, limit);
      });

      await icons.load(0);
      expect(icons.error, isNotNull);
      expect(icons[0], isNull);
      expect(calls, 1);

      icons.retry();
      await Future<void>.delayed(Duration.zero);
      expect(icons.error, isNull);
      expect(icons[2]!.index, 2);
    });

    test('resposta que chega depois do descarte é ignorada', () async {
      final icons = PagedIcons((offset, limit) async => _page(3, offset, limit));
      final loading = icons.load(0);
      icons.dispose();
      await loading;
      expect(icons.total, isNull);
    });
  });

  group('imagem guardada no botão', () {
    testWidgets('imagem pequena fica como veio', (tester) async {
      await tester.runAsync(() async {
        final png = await _png(72, 72);
        expect(base64Decode(await buttonIconFromPack(png, 'png')), png);
      });
    });

    testWidgets('imagem grande é reduzida sem distorcer', (tester) async {
      await tester.runAsync(() async {
        final result = await _decode(await buttonIconFromPack(await _png(576, 288), 'png'));
        expect((result.$1, result.$2), (144, 72));
      });
    });

    testWidgets('imagem pequena em pixels mas pesada é regravada', (tester) async {
      await tester.runAsync(() async {
        // Bytes sobrando depois do fim do PNG, como metadados enormes.
        final png = await _png(100, 100);
        final heavy = Uint8List.fromList([...png, ...Uint8List(300 * 1024)]);
        final result = base64Decode(await buttonIconFromPack(heavy, 'png'));
        expect(result.length, lessThan(128 * 1024));
      });
    });

    testWidgets('GIF animado fica inteiro, para continuar animado', (tester) async {
      await tester.runAsync(() async {
        final gif = _gif(2);
        expect(base64Decode(await buttonIconFromPack(gif, 'gif')), gif);
      });
    });

    testWidgets('GIF parado pesado é regravado; animado grande demais é recusado',
        (tester) async {
      await tester.runAsync(() async {
        final still = base64Decode(await buttonIconFromPack(_gif(1, padding: 200000), 'gif'));
        expect(still.sublist(1, 4), ascii.encode('PNG'));
        await expectLater(
          buttonIconFromPack(_gif(2, padding: kMaxAnimatedIconBytes), 'gif'),
          throwsA(isA<FormatException>()
              .having((e) => e.message, 'message', contains('1 MB'))),
        );
      });
    });

    testWidgets('SVG vira um PNG quadrado, centralizado', (tester) async {
      await tester.runAsync(() async {
        const svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 12">'
            '<rect width="24" height="12" fill="#ff0000"/></svg>';
        final base64 =
            await buttonIconFromPack(Uint8List.fromList(utf8.encode(svg)), 'svg');
        final (width, height, pixels) = await _decode(base64);

        expect((width, height), (144, 144));
        int alpha(int x, int y) => pixels[(y * width + x) * 4 + 3];
        expect(alpha(72, 72), 255);
        expect(pixels[(72 * width + 72) * 4], 255);
        // Faixas transparentes em cima e embaixo.
        expect(alpha(72, 10), 0);
        expect(alpha(72, 134), 0);
      });
    });

    testWidgets('arquivo que não abre dá uma mensagem para a pessoa', (tester) async {
      await tester.runAsync(() async {
        for (final type in ['png', 'svg']) {
          await expectLater(
            buttonIconFromPack(Uint8List.fromList(utf8.encode('lixo <')), type),
            throwsA(isA<FormatException>()
                .having((e) => e.message, 'message', contains('Escolha outro'))),
          );
        }
      });
    });
  });

  group('seletor', () {
    late _MockClient client;

    setUp(() {
      client = _MockClient();
      registerFallbackValue(CancelToken());
      when(() => client.getIconPacks()).thenAnswer((_) async => [
            {
              'id': 'a-0123abcd',
              'name': 'Pacote grande',
              'author': 'Autora',
              'version': '2.0',
              'hasLicense': false,
              'count': 5000,
              'skipped': {'tooLarge': 3},
            }
          ]);
      when(() => client.getPackIcons(any(),
          query: any(named: 'query'),
          offset: any(named: 'offset'),
          limit: any(named: 'limit'))).thenAnswer((call) async => _page(
            call.namedArguments[#query] == '' ? 5000 : 0,
            call.namedArguments[#offset] as int,
            call.namedArguments[#limit] as int,
          ));
      when(() => client.getPackIconImage(any(), any(),
              cancelToken: any(named: 'cancelToken')))
          .thenAnswer((_) async => _gif(1));
    });

    testWidgets('mostra autor, licença e ignorados, e baixa só o que aparece',
        (tester) async {
      tester.view.physicalSize = const Size(900, 800);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);

      await tester.pumpWidget(MaterialApp(home: IconPackDialog(client: client)));
      await tester.pumpAndSettle();

      expect(find.textContaining('Autor: Autora'), findsOneWidget);
      expect(find.textContaining('não traz um arquivo de licença'), findsOneWidget);
      expect(find.textContaining('Ícones ignorados: 3'), findsOneWidget);
      final images = verify(() => client.getPackIconImage(any(), any(),
          cancelToken: any(named: 'cancelToken'))).callCount;
      expect(images, inInclusiveRange(1, 150));
      verify(() => client.getPackIcons('a-0123abcd', query: '', offset: 0, limit: 100))
          .called(1);
      verifyNoMoreInteractionsWithPages(client);

      await tester.enterText(find.byType(TextField), 'nada');
      await tester.pump(const Duration(milliseconds: 400));
      await tester.pumpAndSettle();
      expect(find.text('Nenhum ícone encontrado.'), findsOneWidget);
    });

    testWidgets('num celular deitado nada estoura e a busca fica à mão', (tester) async {
      tester.view.physicalSize = const Size(640, 320);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);

      await tester.pumpWidget(MaterialApp(home: IconPackDialog(client: client)));
      await tester.pumpAndSettle();
      await tester.drag(find.byType(CustomScrollView), const Offset(0, -2000));
      await tester.pumpAndSettle();

      expect(tester.takeException(), isNull);
      expect(find.byType(TextField).hitTestable(), findsOneWidget);
    });

    testWidgets('PC sem pacotes de ícones pede para atualizar', (tester) async {
      final request = RequestOptions(path: '/api/iconpacks');
      when(() => client.getIconPacks()).thenThrow(DioException(
          requestOptions: request,
          response: Response(requestOptions: request, statusCode: 404)));

      await tester.pumpWidget(MaterialApp(home: IconPackDialog(client: client)));
      await tester.pumpAndSettle();

      expect(find.textContaining('Atualize o DroidDeck no PC'), findsOneWidget);
    });
  });
}

/// Nenhuma página além da primeira foi pedida (a grade não rolou).
void verifyNoMoreInteractionsWithPages(DroidDeckClient client) {
  verifyNever(() => client.getPackIcons(any(),
      query: any(named: 'query'),
      offset: any(named: 'offset', that: greaterThan(0)),
      limit: any(named: 'limit')));
}
