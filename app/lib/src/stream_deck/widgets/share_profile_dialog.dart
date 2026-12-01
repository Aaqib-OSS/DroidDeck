import 'package:droiddeck/core/core.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:share_plus/share_plus.dart';

import '../../connection/browser_url.dart';

/// Compartilhar um perfil: link do site (que mostra o perfil e importa no PC de quem
/// abrir) e o mesmo link em QR.
class ShareProfileDialog extends StatefulWidget {
  final DeckProfile profile;

  const ShareProfileDialog({super.key, required this.profile});

  static Future<void> show(BuildContext context, DeckProfile profile) => showDialog(
        context: context,
        builder: (_) => ShareProfileDialog(profile: profile),
      );

  @override
  State<ShareProfileDialog> createState() => _ShareProfileDialogState();
}

class _ShareProfileDialogState extends State<ShareProfileDialog> {
  final _client = Injector.get<DroidDeckClient>();
  Map<String, dynamic>? _share;
  List<int>? _qr;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final share = Map<String, dynamic>.from(
          await _client.getJson('/api/share/${widget.profile.id}') as Map);
      List<int>? qr;
      if (share['qr'] == true) qr = await _client.getBytes('/api/share/${widget.profile.id}/qr');
      if (!mounted) return;
      setState(() {
        _share = share;
        _qr = qr;
      });
    } catch (_) {
      if (mounted) setState(() => _error = tr('O PC não respondeu.'));
    }
  }

  @override
  Widget build(BuildContext context) {
    final url = _share?['url'] as String?;
    final muted = Theme.of(context).textTheme.bodySmall;
    return AlertDialog(
      title: Text(tr('Compartilhar "{name}"', {'name': widget.profile.name})),
      content: SizedBox(
        width: 380,
        child: _error != null
            ? Text(_error!)
            : url == null
                ? const SizedBox(height: 120, child: Center(child: CircularProgressIndicator()))
                : SingleChildScrollView(
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        Text(tr('Quem abrir o link vê os botões e importa o perfil no próprio '
                            'PC com um clique.')),
                        if (_qr != null) ...[
                          const SizedBox(height: 16),
                          Center(
                            child: Container(
                              color: Colors.white,
                              padding: const EdgeInsets.all(8),
                              child: Image.memory(Uint8List.fromList(_qr!), width: 220, height: 220),
                            ),
                          ),
                        ],
                        if (_share?['images'] == true) ...[
                          const SizedBox(height: 12),
                          Text(
                              tr('Imagens próprias não vão no link (ficam os ícones). Para '
                                  'levar tudo, use o backup.'),
                              style: muted),
                        ],
                      ],
                    ),
                  ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: Text(tr('Fechar'))),
        if (url != null)
          OutlinedButton.icon(
            onPressed: () => SharePlus.instance.share(ShareParams(
                text: tr('Meu perfil do DroidDeck: {url}', {'url': url}))),
            icon: const Icon(Icons.share, size: 18),
            label: Text(tr('Enviar')),
          ),
        if (url != null)
          FilledButton.icon(
            onPressed: () async {
              await Clipboard.setData(ClipboardData(text: url));
              if (context.mounted) {
                ScaffoldMessenger.of(context)
                    .showSnackBar(SnackBar(content: Text(tr('Link copiado.'))));
              }
            },
            icon: const Icon(Icons.link, size: 18),
            label: Text(tr('Copiar link')),
          ),
      ],
    );
  }
}

/// Aberto pelo link de um perfil compartilhado (?import=...): pergunta e importa.
/// [onImported] recebe o id do perfil novo.
Future<void> importSharedProfileFromUrl(
    BuildContext context, ValueChanged<String> onImported) async {
  final data = Uri.base.queryParameters['import'];
  if (data == null || data.isEmpty) return;
  clearUrlParam('import');
  final messenger = ScaffoldMessenger.of(context);
  void failed(DioException e) {
    final err = e.response?.data;
    messenger.showSnackBar(SnackBar(
        content: Text(err is Map && err['error'] is String
            ? err['error'] as String
            : tr('O PC não respondeu.'))));
  }

  final client = Injector.get<DroidDeckClient>();
  final Map<String, dynamic> preview;
  try {
    preview = Map<String, dynamic>.from(
        await client.postJson('/api/share/preview', {'data': data}) as Map);
  } on DioException catch (e) {
    failed(e);
    return;
  }
  if (!context.mounted) return;
  final keep = await showDialog<bool>(
    context: context,
    builder: (_) => ImportSharedDialog(
      privileged: [
        for (final item in preview['privileged'] as List? ?? const [])
          Map<String, dynamic>.from(item as Map)
      ],
      canKeep: preview['canKeep'] == true,
    ),
  );
  if (keep == null || !context.mounted) return;
  try {
    final r = Map<String, dynamic>.from(await client
        .postJson('/api/share/import', {'data': data, 'keepPrivileged': keep}) as Map);
    final stripped = (r['stripped'] as num?)?.toInt() ?? 0;
    messenger.showSnackBar(SnackBar(
      content: Text([
        tr('Perfil "{name}" importado.', {'name': r['name']}),
        if (stripped > 0)
          tr('Ações que executam algo no PC removidas: {n}.', {'n': stripped}),
      ].join(' ')),
    ));
    onImported(r['profileId'] as String);
  } on DioException catch (e) {
    failed(e);
  }
}

/// Pergunta antes de importar um perfil de link. Lista o que executaria algo no PC e só
/// mantém essas ações se a pessoa marcar. Fecha com null (cancelou) ou com a escolha de
/// mantê-las.
class ImportSharedDialog extends StatefulWidget {
  /// Itens do POST /api/share/preview: label, row, column, gesture, type e detail.
  final List<Map<String, dynamic>> privileged;
  final bool canKeep;

  const ImportSharedDialog({super.key, required this.privileged, required this.canKeep});

  @override
  State<ImportSharedDialog> createState() => _ImportSharedDialogState();
}

class _ImportSharedDialogState extends State<ImportSharedDialog> {
  bool _keep = false;

  static String _typeName(String type) => switch (type) {
        'hotkey' => tr('Atalho de teclado'),
        'key' || 'keyboard_key' || 'send_key' => tr('Tecla do teclado'),
        'launch_app' || 'launchapp' => tr('Abrir programa ou site'),
        'activatewindow' => tr('Ativar janela'),
        'http' => tr('Requisição HTTP'),
        'script' => tr('Script'),
        'network' => tr('Mensagem de rede'),
        'plugin' => tr('Ação de plugin'),
        'command' => tr('Comando que roda sozinho'),
        'url' => tr('Endereço consultado sozinho'),
        _ => type,
      };

  static String _gestureName(String gesture) => switch (gesture) {
        'longPress' => tr('toque longo'),
        'doubleTap' => tr('toque duplo'),
        'active' => tr('quando ligado'),
        _ => '',
      };

  Widget _item(BuildContext context, Map<String, dynamic> item) {
    final label = (item['label'] as String? ?? '').trim();
    final name = label.isNotEmpty
        ? label
        : tr('Botão na linha {row}, coluna {column}', {
            'row': ((item['row'] as num?)?.toInt() ?? 0) + 1,
            'column': ((item['column'] as num?)?.toInt() ?? 0) + 1,
          });
    final gesture = _gestureName(item['gesture'] as String? ?? '');
    final detail = item['detail'] as String? ?? '';
    return Padding(
      padding: const EdgeInsets.only(top: 12),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
              [name, _typeName(item['type'] as String? ?? ''), if (gesture.isNotEmpty) gesture]
                  .join(' · '),
              style: const TextStyle(fontWeight: FontWeight.w600)),
          if (detail.isNotEmpty)
            SelectableText(detail, style: Theme.of(context).textTheme.bodySmall),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final risky = widget.privileged.isNotEmpty;
    return AlertDialog(
      title: Text(tr('Importar perfil compartilhado?')),
      content: SizedBox(
        width: 440,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text(tr('O perfil do link entra como um perfil novo; nada do seu deck é apagado.')),
              if (risky) ...[
                const SizedBox(height: 16),
                Text(
                    tr('Este perfil tem ações que executam algo no seu PC. Algumas rodam sem '
                        'você apertar nada.'),
                    style: TextStyle(color: Theme.of(context).colorScheme.error)),
                for (final item in widget.privileged) _item(context, item),
                const SizedBox(height: 12),
                if (widget.canKeep)
                  CheckboxListTile(
                    value: _keep,
                    onChanged: (v) => setState(() => _keep = v ?? false),
                    contentPadding: EdgeInsets.zero,
                    controlAffinity: ListTileControlAffinity.leading,
                    title: Text(tr('Manter essas ações')),
                    subtitle: Text(tr('Marque só se você confia em quem mandou o link. Sem '
                        'marcar, o perfil entra sem elas.')),
                  )
                else
                  Text(tr('Fora do PC, o perfil entra sem essas ações.')),
              ],
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: Text(tr('Cancelar'))),
        FilledButton(
            onPressed: () => Navigator.pop(context, _keep && widget.canKeep),
            child: Text(tr('Importar'))),
      ],
    );
  }
}
