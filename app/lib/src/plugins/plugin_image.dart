import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';

/// Imagem vinda de um plugin: só data URI de imagem (PNG, WEBP, SVG...). Nada é buscado na
/// rede: outro endereço vira o [fallback], e o leitor de SVG só abre imagens embutidas em
/// data URI. Imagem quebrada também vira o [fallback].
class PluginImage extends StatefulWidget {
  final String? data;
  final double? size;
  final BoxFit fit;
  final Widget fallback;

  const PluginImage({
    super.key,
    required this.data,
    this.size,
    this.fit = BoxFit.contain,
    this.fallback = const Icon(Icons.extension),
  });

  /// Tipo e bytes de um data URI de imagem; null se não for um que dê para ler.
  static ({bool svg, Uint8List bytes})? parse(String? data) {
    if (data == null || !data.startsWith('data:image/')) return null;
    final comma = data.indexOf(',');
    if (comma < 0) return null;
    final header = data.substring(0, comma);
    try {
      final body = data.substring(comma + 1);
      final bytes = header.endsWith(';base64')
          ? base64Decode(body)
          : utf8.encode(Uri.decodeComponent(body));
      if (bytes.isEmpty) return null;
      return (svg: header.startsWith('data:image/svg+xml'), bytes: bytes);
    } catch (_) {
      return null;
    }
  }

  @override
  State<PluginImage> createState() => _PluginImageState();
}

class _PluginImageState extends State<PluginImage> {
  // Decodificar uma vez por imagem: o mesmo objeto de bytes reaproveita o cache do Flutter.
  Uint8List? _bytes;
  String? _svg;

  @override
  void initState() {
    super.initState();
    _decode();
  }

  @override
  void didUpdateWidget(PluginImage old) {
    super.didUpdateWidget(old);
    if (old.data != widget.data) _decode();
  }

  void _decode() {
    _bytes = null;
    _svg = null;
    final parsed = PluginImage.parse(widget.data);
    if (parsed == null) return;
    if (parsed.svg) {
      _svg = utf8.decode(parsed.bytes, allowMalformed: true);
    } else {
      _bytes = parsed.bytes;
    }
  }

  Widget _broken() => SizedBox(
        width: widget.size,
        height: widget.size,
        child: Center(child: widget.fallback),
      );

  @override
  Widget build(BuildContext context) {
    // Sem chave pela imagem: numa troca, a anterior fica na tela até a nova estar pronta
    // (um plugin que anima a tecla não pisca).
    if (_svg case final svg?) {
      return SvgPicture.string(
        svg,
        width: widget.size,
        height: widget.size,
        fit: widget.fit,
        excludeFromSemantics: true,
        errorBuilder: (_, __, ___) => _broken(),
      );
    }
    if (_bytes case final bytes?) {
      return Image.memory(
        bytes,
        width: widget.size,
        height: widget.size,
        fit: widget.fit,
        gaplessPlayback: true,
        excludeFromSemantics: true,
        filterQuality: FilterQuality.medium,
        errorBuilder: (_, __, ___) => _broken(),
      );
    }
    return _broken();
  }
}

/// Ícone de um plugin ou de uma ação sobre um quadrado escuro: os ícones do Stream Deck
/// costumam ser brancos e sumiriam num tema claro.
class PluginIconBadge extends StatelessWidget {
  final String? data;
  final double size;

  const PluginIconBadge({super.key, required this.data, this.size = 40});

  @override
  Widget build(BuildContext context) => Container(
        width: size,
        height: size,
        padding: EdgeInsets.all(size * 0.12),
        decoration: BoxDecoration(
          color: const Color(0xFF2A2A30),
          borderRadius: BorderRadius.circular(8),
        ),
        child: PluginImage(
          data: data,
          fallback: Icon(Icons.extension, size: size * 0.55, color: const Color(0xFFF4F4F5)),
        ),
      );
}
