import 'dart:async';
import 'dart:typed_data';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/stream_deck/backup/backup_file.dart';
import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';

import 'icon_pack.dart';
import 'pack_icon_image.dart';
import 'paged_icons.dart';

/// Maior arquivo que o PC aceita (IconPackService.MaxArchiveSize).
const _maxPackBytes = 100 * 1024 * 1024;

/// Abre os pacotes de ícones do PC. Devolve o ícone escolhido pronto para o botão
/// (base64), ou null.
Future<String?> pickPackIcon(BuildContext context) => showDialog<String>(
  context: context,
  builder: (_) => const IconPackDialog(),
);

/// Escolher um ícone de um pacote, e também importar e excluir pacotes.
class IconPackDialog extends StatefulWidget {
  const IconPackDialog({super.key, this.client});

  /// Só os testes passam outro.
  final DroidDeckClient? client;

  @override
  State<IconPackDialog> createState() => _IconPackDialogState();
}

class _IconPackDialogState extends State<IconPackDialog> {
  late final _client = widget.client ?? Injector.get<DroidDeckClient>();
  final _search = TextEditingController();
  final _scroll = ScrollController();

  /// Imagens já baixadas, para rolar de volta sem pedir de novo.
  final _images = <int, Uint8List>{};
  static const _maxImages = 600;

  List<IconPack>? _packs;
  IconPack? _pack;
  PagedIcons? _icons;
  Timer? _debounce;
  String? _error;

  /// Resultado da última importação.
  String? _notice;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _loadPacks();
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _icons?.dispose();
    _search.dispose();
    _scroll.dispose();
    super.dispose();
  }

  static String _errorText(Object e) {
    if (e is DioException && e.response != null) {
      if (e.response!.statusCode == 404) {
        return tr('Atualize o DroidDeck no PC para usar pacotes de ícones.');
      }
      if (e.response!.statusCode == 413) return _tooLarge();
    }
    return friendlyError(e);
  }

  static String _tooLarge() => tr(
    'O pacote de ícones é grande demais (máximo de {max} MB).',
    {'max': 100},
  );

  Future<void> _loadPacks({String? select}) async {
    try {
      final packs = (await _client.getIconPacks())
          .map(IconPack.fromJson)
          .toList();
      if (!mounted) return;
      final wanted = select ?? _pack?.id;
      setState(() {
        _packs = packs;
        _error = null;
      });
      _select(
        packs.where((p) => p.id == wanted).firstOrNull ?? packs.firstOrNull,
      );
    } catch (e) {
      if (mounted) setState(() => _error = _errorText(e));
    }
  }

  void _select(IconPack? pack) {
    _debounce?.cancel();
    _images.clear();
    _search.clear();
    _pack = pack;
    _newSearch();
  }

  void _newSearch() {
    final pack = _pack;
    final query = _search.text.trim();
    final old = _icons;
    setState(() {
      _icons = pack == null
          ? null
          : (PagedIcons(
              (offset, limit) => _client.getPackIcons(
                pack.id,
                query: query,
                offset: offset,
                limit: limit,
              ),
            )..load(0));
    });
    old?.dispose();
    if (_scroll.hasClients) _scroll.jumpTo(0);
  }

  Future<Uint8List> _image(String packId, int index, CancelToken cancel) async {
    final cached = _images[index];
    if (cached != null) return cached;
    final bytes = await _client.getPackIconImage(
      packId,
      index,
      cancelToken: cancel,
    );
    if (_pack?.id == packId) {
      if (_images.length >= _maxImages) _images.remove(_images.keys.first);
      _images[index] = bytes;
    }
    return bytes;
  }

  Future<void> _choose(PackIcon icon) async {
    if (_busy) return;
    final navigator = Navigator.of(context);
    final route = ModalRoute.of(context);
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final bytes = await _image(_pack!.id, icon.index, CancelToken());
      final base64 = await buttonIconFromPack(bytes, icon.type);
      // A janela pode ter sido fechada enquanto o ícone vinha.
      if (mounted && (route?.isCurrent ?? false)) navigator.pop(base64);
    } on FormatException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } catch (e) {
      if (mounted) setState(() => _error = _errorText(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _import() async {
    // Fora do _busy: cancelar o seletor do navegador pode nunca responder.
    final bytes = await pickBackupFile(accept: '.streamDeckIconPack,.zip');
    if (bytes == null || !mounted || _busy) return;
    if (bytes.length > _maxPackBytes) {
      setState(() => _error = _tooLarge());
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
    });
    try {
      final pack = IconPack.fromJson(await _client.importIconPack(bytes));
      await _loadPacks(select: pack.id);
      if (mounted) {
        setState(
          () => _notice = tr('Pacote "{name}" importado: {count} ícones.', {
            'name': pack.name,
            'count': pack.count,
          }),
        );
      }
    } catch (e) {
      if (mounted) setState(() => _error = _errorText(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _delete(IconPack pack) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(tr('Excluir pacote {name}', {'name': pack.name})),
        content: Text(
          tr(
            'O pacote sai do PC. Os botões que já usam ícones dele não mudam.',
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(ctx, false),
            child: Text(tr('Cancelar')),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(ctx, true),
            child: Text(tr('Excluir')),
          ),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    setState(() {
      _busy = true;
      _notice = null;
    });
    try {
      try {
        await _client.deleteIconPack(pack.id);
      } on DioException catch (e) {
        // Já tinha sido excluído por outro aparelho.
        if (e.response?.statusCode != 404) rethrow;
      }
      await _loadPacks();
    } catch (e) {
      if (mounted) setState(() => _error = _errorText(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _showLicense(IconPack pack) async {
    final String text;
    try {
      text = await _client.getIconPackLicense(pack.id);
    } catch (e) {
      if (mounted) setState(() => _error = _errorText(e));
      return;
    }
    if (!mounted) return;
    // Há licenças enormes (a CC0 com anexos passa de 200 KB): uma linha por vez.
    final lines = text.split('\n');
    await showDialog<void>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(tr('Licença de {name}', {'name': pack.name})),
        content: SizedBox(
          width: 560,
          height: 420,
          child: SelectionArea(
            child: ListView.builder(
              itemCount: lines.length,
              itemBuilder: (_, i) => Text(lines[i].trimRight()),
            ),
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(ctx),
            child: Text(tr('Fechar')),
          ),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    return Dialog(
      insetPadding: const EdgeInsets.all(16),
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 720, maxHeight: 680),
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: _buildBody(context),
        ),
      ),
    );
  }

  Widget _buildBody(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(fontSize: 12, color: scheme.onSurfaceVariant);
    final packs = _packs;
    final pack = _pack;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Row(
          children: [
            Expanded(
              child: Text(
                tr('Pacotes de ícones'),
                style: Theme.of(context).textTheme.titleLarge,
              ),
            ),
            IconButton(
              tooltip: tr('Fechar'),
              icon: const Icon(Icons.close),
              onPressed: () => Navigator.pop(context),
            ),
          ],
        ),
        if (_busy) const LinearProgressIndicator(),
        if (_error != null) ...[
          const SizedBox(height: 8),
          Row(
            children: [
              Icon(Icons.error_outline, size: 18, color: scheme.error),
              const SizedBox(width: 8),
              Expanded(child: Text(_error!)),
              if (packs == null)
                TextButton(
                  onPressed: _loadPacks,
                  child: Text(tr('Tentar de novo')),
                ),
            ],
          ),
        ],
        const SizedBox(height: 8),
        Expanded(
          child: packs == null
              ? (_error == null
                    ? const Center(child: CircularProgressIndicator())
                    : const SizedBox())
              // Tudo rola junto: num celular deitado o cabeçalho não cabe com a grade.
              : CustomScrollView(
                  controller: _scroll,
                  slivers: [
                    SliverToBoxAdapter(child: _buildHeader(packs, muted)),
                    if (pack != null) ...[
                      PinnedHeaderSliver(child: _buildSearch(context)),
                      _buildGrid(pack, muted),
                    ],
                  ],
                ),
        ),
      ],
    );
  }

  Widget _buildHeader(List<IconPack> packs, TextStyle muted) {
    final pack = _pack;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (_notice != null) ...[Text(_notice!), const SizedBox(height: 8)],
        if (packs.isNotEmpty)
          Row(
            children: [
              Expanded(
                child: DropdownButton<String>(
                  isExpanded: true,
                  value: pack?.id,
                  items: [
                    for (final p in packs)
                      DropdownMenuItem(
                        value: p.id,
                        child: Text(
                          '${p.name} (${p.count})',
                          overflow: TextOverflow.ellipsis,
                        ),
                      ),
                  ],
                  onChanged: _busy
                      ? null
                      : (id) {
                          _notice = null;
                          _select(packs.firstWhere((p) => p.id == id));
                        },
                ),
              ),
              if (pack != null)
                IconButton(
                  tooltip: tr('Excluir pacote {name}', {'name': pack.name}),
                  icon: const Icon(Icons.delete_outline),
                  onPressed: _busy ? null : () => _delete(pack),
                ),
            ],
          ),
        if (pack != null) _buildCredits(pack, muted),
        const SizedBox(height: 8),
        if (canPickBackup)
          Align(
            alignment: Alignment.centerLeft,
            child: OutlinedButton.icon(
              onPressed: _busy ? null : _import,
              icon: const Icon(Icons.upload_file, size: 18),
              label: Text(tr('Importar pacote')),
            ),
          )
        else
          Text(
            tr('Para importar um pacote, use o configurador no PC.'),
            style: muted,
          ),
        if (pack == null) ...[
          const SizedBox(height: 32),
          Text(
            tr('Nenhum pacote instalado.'),
            style: muted,
            textAlign: TextAlign.center,
          ),
        ],
      ],
    );
  }

  Widget _buildSearch(BuildContext context) {
    final theme = Theme.of(context);
    return ColoredBox(
      // Os ícones passam por baixo.
      color:
          theme.dialogTheme.backgroundColor ??
          theme.colorScheme.surfaceContainerHigh,
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 8),
        child: TextField(
          controller: _search,
          decoration: InputDecoration(
            labelText: tr('Buscar ícone'),
            prefixIcon: const Icon(Icons.search),
            border: const OutlineInputBorder(),
            isDense: true,
          ),
          onChanged: (_) {
            _debounce?.cancel();
            _debounce = Timer(const Duration(milliseconds: 300), _newSearch);
          },
        ),
      ),
    );
  }

  /// Quem fez e com que licença: os ícones são de terceiros.
  Widget _buildCredits(IconPack pack, TextStyle muted) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          [
            pack.author.isEmpty
                ? tr('Autor não informado')
                : tr('Autor: {name}', {'name': pack.author}),
            if (pack.version.isNotEmpty)
              tr('versão {version}', {'version': pack.version}),
          ].join(' · '),
          style: muted,
        ),
        if (pack.url.isNotEmpty) SelectableText(pack.url, style: muted),
        if (pack.hasLicense)
          TextButton.icon(
            onPressed: () => _showLicense(pack),
            icon: const Icon(Icons.description_outlined, size: 18),
            label: Text(tr('Ver licença')),
          )
        else
          Text(
            tr(
              'O pacote não traz um arquivo de licença. Confira os termos com o autor.',
            ),
            style: muted,
          ),
        if (pack.skipped > 0)
          Text(
            tr(
              'Ícones ignorados: {total} (tipo sem suporte: {unsupported}; grandes demais: '
              '{large}; SVG não aceito: {unsafe}; inválidos ou ausentes: {invalid}).',
              {
                'total': pack.skipped,
                'unsupported': pack.skippedUnsupported,
                'large': pack.skippedTooLarge,
                'unsafe': pack.skippedUnsafe,
                'invalid': pack.skippedInvalid,
              },
            ),
            style: muted,
          ),
      ],
    );
  }

  Widget _buildGrid(IconPack pack, TextStyle muted) {
    final icons = _icons;
    if (icons == null) return const SliverToBoxAdapter();
    Widget message(Widget child) => SliverToBoxAdapter(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: Center(child: child),
      ),
    );
    return ListenableBuilder(
      listenable: icons,
      builder: (context, _) {
        final retry = icons.error == null
            ? null
            : Row(
                mainAxisAlignment: MainAxisAlignment.center,
                children: [
                  Flexible(child: Text(_errorText(icons.error!))),
                  TextButton(
                    onPressed: icons.retry,
                    child: Text(tr('Tentar de novo')),
                  ),
                ],
              );
        final total = icons.total;
        if (total == null) {
          return message(retry ?? const CircularProgressIndicator());
        }
        if (total == 0) {
          return message(Text(tr('Nenhum ícone encontrado.'), style: muted));
        }
        return SliverMainAxisGroup(
          slivers: [
            if (retry != null) SliverToBoxAdapter(child: retry),
            // O builder só monta (e baixa) o que está perto de aparecer.
            SliverGrid.builder(
              gridDelegate: const SliverGridDelegateWithMaxCrossAxisExtent(
                maxCrossAxisExtent: 72,
                mainAxisSpacing: 8,
                crossAxisSpacing: 8,
              ),
              itemCount: total,
              itemBuilder: (context, i) {
                final icon = icons[i];
                // Cinza médio: aparecem os ícones claros e também os de marca escura.
                return Material(
                  key: ValueKey('${pack.id}/${icon?.index ?? 'at$i'}'),
                  color: const Color(0xFF52525B),
                  borderRadius: BorderRadius.circular(8),
                  child: icon == null
                      ? null
                      : Tooltip(
                          message: icon.name,
                          child: InkWell(
                            borderRadius: BorderRadius.circular(8),
                            onTap: _busy ? null : () => _choose(icon),
                            child: Padding(
                              padding: const EdgeInsets.all(10),
                              child: _Thumbnail(
                                icon: icon,
                                load: (cancel) =>
                                    _image(pack.id, icon.index, cancel),
                              ),
                            ),
                          ),
                        ),
                );
              },
            ),
          ],
        );
      },
    );
  }
}

/// A miniatura de um ícone; o pedido é cancelado se ela sair da tela antes de chegar.
class _Thumbnail extends StatefulWidget {
  const _Thumbnail({required this.icon, required this.load});

  final PackIcon icon;
  final Future<Uint8List> Function(CancelToken cancel) load;

  @override
  State<_Thumbnail> createState() => _ThumbnailState();
}

class _ThumbnailState extends State<_Thumbnail> {
  final _cancel = CancelToken();
  late final Future<Uint8List> _bytes = widget.load(_cancel);

  @override
  void dispose() {
    _cancel.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    const broken = Icon(Icons.broken_image_outlined, color: Color(0xFFA1A1AA));
    return FutureBuilder<Uint8List>(
      future: _bytes,
      builder: (context, snapshot) {
        if (snapshot.hasError) return broken;
        final bytes = snapshot.data;
        if (bytes == null) return const SizedBox();
        if (widget.icon.type == 'svg') {
          return SvgPicture.memory(
            bytes,
            semanticsLabel: widget.icon.name,
            errorBuilder: (_, __, ___) => broken,
          );
        }
        return Image.memory(
          bytes,
          cacheWidth: kPackIconSize,
          fit: BoxFit.contain,
          semanticLabel: widget.icon.name,
          gaplessPlayback: true,
          errorBuilder: (_, __, ___) => broken,
        );
      },
    );
  }
}
