import 'dart:convert';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:droiddeck/core/core.dart';
import 'package:flutter_svg/flutter_svg.dart';

/// Lado do ícone guardado no botão: o tamanho dos pacotes do Stream Deck.
const kPackIconSize = 144;

/// Maior GIF ou WEBP animado que um botão guarda inteiro (o perfil vai para o celular a
/// cada mudança). O PC já deixa os maiores de fora na importação.
const kMaxAnimatedIconBytes = 1024 * 1024;

/// Imagem parada e pequena vai como veio; acima disto é regravada.
const _maxKeptBytes = 128 * 1024;

/// A cópia de um ícone de pacote que fica no botão (iconBase64), no que o celular e o
/// navegador sabem desenhar:
///
/// - SVG vira um PNG de 144×144;
/// - imagem parada vira um PNG de até 144 px (ou fica como veio, se já for pequena);
/// - GIF e WEBP animados ficam como estão, para não perder a animação.
///
/// Lança [FormatException] com a mensagem para a pessoa.
Future<String> buttonIconFromPack(Uint8List bytes, String type) async {
  try {
    if (type == 'svg') return base64Encode(await _renderSvg(bytes));
    final codec = await ui.instantiateImageCodec(bytes);
    try {
      if (codec.frameCount > 1) {
        if (bytes.length > kMaxAnimatedIconBytes) {
          throw FormatException(tr('Ícone animado grande demais (máximo de 1 MB).'));
        }
        return base64Encode(bytes);
      }
      final image = (await codec.getNextFrame()).image;
      try {
        final longest = image.width > image.height ? image.width : image.height;
        if (longest <= kPackIconSize && bytes.length <= _maxKeptBytes) {
          return base64Encode(bytes);
        }
        final scale = longest > kPackIconSize ? kPackIconSize / longest : 1.0;
        final width = (image.width * scale).round().clamp(1, kPackIconSize);
        final height = (image.height * scale).round().clamp(1, kPackIconSize);
        return base64Encode(await _toPng(width, height, (canvas) {
          canvas.drawImageRect(
            image,
            ui.Rect.fromLTWH(0, 0, image.width.toDouble(), image.height.toDouble()),
            ui.Rect.fromLTWH(0, 0, width.toDouble(), height.toDouble()),
            ui.Paint()..filterQuality = ui.FilterQuality.high,
          );
        }));
      } finally {
        image.dispose();
      }
    } finally {
      codec.dispose();
    }
  } on FormatException catch (e) {
    // O leitor de SVG também lança FormatException, com texto técnico.
    if (type != 'svg') rethrow;
    throw FormatException(_unreadable(), e.source);
  } catch (_) {
    throw FormatException(_unreadable());
  }
}

String _unreadable() => tr('Não deu para abrir este ícone. Escolha outro.');

/// Desenha o SVG no meio de um quadrado, sem distorcer.
Future<Uint8List> _renderSvg(Uint8List bytes) async {
  final info = await vg.loadPicture(SvgStringLoader(utf8.decode(bytes)), null);
  try {
    final size = info.size;
    if (!(size.width > 0 && size.height > 0 && size.isFinite)) {
      throw const FormatException('SVG without a size');
    }
    final scale = kPackIconSize / size.longestSide;
    return await _toPng(kPackIconSize, kPackIconSize, (canvas) {
      canvas.translate((kPackIconSize - size.width * scale) / 2,
          (kPackIconSize - size.height * scale) / 2);
      canvas.scale(scale);
      canvas.drawPicture(info.picture);
    });
  } finally {
    info.picture.dispose();
  }
}

Future<Uint8List> _toPng(int width, int height, void Function(ui.Canvas) draw) async {
  final recorder = ui.PictureRecorder();
  draw(ui.Canvas(recorder));
  final picture = recorder.endRecording();
  final image = await picture.toImage(width, height);
  try {
    final data = await image.toByteData(format: ui.ImageByteFormat.png);
    return data!.buffer.asUint8List(data.offsetInBytes, data.lengthInBytes);
  } finally {
    image.dispose();
    picture.dispose();
  }
}
