import 'dart:async';
import 'dart:convert';

import 'package:droiddeck/core/core.dart';
import 'package:flutter/material.dart';

import 'inspector_frame.dart';

/// Um gesto de um botão como está salvo no PC (não como está no formulário).
class SavedSlot {
  final String buttonId;

  /// 'tap', 'longPress', 'doubleTap' ou 'active'.
  final String slot;
  final DeckAction? action;

  /// O botão pode ser segurado de verdade neste gesto (ver canHoldPlugin).
  final bool holdable;

  const SavedSlot({required this.buttonId, required this.slot, this.action, this.holdable = false});
}

/// O botão salvo de que a tela de configuração trata.
class SavedPluginAction {
  final String buttonId;

  /// 'tap', 'longPress', 'doubleTap' ou 'active'; num passo de multi-ação, o gesto mais
  /// a chave do passo ("tap:i-abc").
  final String slot;
  final String plugin;
  final String action;

  const SavedPluginAction({
    required this.buttonId,
    required this.slot,
    required this.plugin,
    required this.action,
  });

  /// O que está salvo neste gesto, se for uma ação de plugin.
  static SavedPluginAction? of(String buttonId, String slot, DeckAction? saved) {
    final plugin = saved?.parameters['plugin'], action = saved?.parameters['action'];
    if (buttonId.isEmpty || saved?.type != 'plugin' || plugin == null || action == null) {
      return null;
    }
    return SavedPluginAction(buttonId: buttonId, slot: slot, plugin: plugin, action: action);
  }

  /// O passo [instance] da multi-ação salva, se ele está salvo com este plugin e ação.
  /// Passo sem id (escrito à mão) não tem tela de configuração.
  static SavedPluginAction? ofStep(SavedSlot saved, String? instance, String plugin, String action) {
    final multi = saved.action;
    if (saved.buttonId.isEmpty || instance == null || multi?.type != 'multi') return null;
    try {
      final steps = jsonDecode(multi!.parameters['steps'] ?? '[]') as List;
      final matches = steps.where((s) {
        if (s is! Map || s['type'] != 'plugin') return false;
        final p = s['parameters'];
        return p is Map && p['instance'] == instance;
      }).toList();
      // Id repetido: o PC não diria de qual passo é.
      if (matches.length != 1) return null;
      final p = (matches.single as Map)['parameters'] as Map;
      if (p['plugin'] != plugin || p['action'] != action) return null;
    } catch (_) {
      return null;
    }
    return SavedPluginAction(
        buttonId: saved.buttonId, slot: '${saved.slot}:i-$instance', plugin: plugin, action: action);
  }
}

typedef InspectorFrameBuilder = Widget Function(String url, {required VoidCallback onLeftPage});

/// A tela de configuração (Property Inspector) de uma ação, num iframe isolado. Abre uma
/// sessão no PC e a encerra ao fechar.
class PluginInspectorDialog extends StatefulWidget {
  final SavedPluginAction target;
  final String title;

  /// Trocado nos testes (o iframe só existe no navegador).
  final InspectorFrameBuilder frameBuilder;

  const PluginInspectorDialog({
    super.key,
    required this.target,
    required this.title,
    this.frameBuilder = buildInspectorFrame,
  });

  /// O endereço que o PC devolveu é o do servidor das telas: 127.0.0.1, outra porta que
  /// não a do configurador, e dentro de /pi/. Qualquer outra coisa não vira iframe.
  static bool isInspectorUrl(String url, {required int configuratorPort}) {
    final uri = Uri.tryParse(url);
    return uri != null &&
        uri.scheme == 'http' &&
        uri.host == '127.0.0.1' &&
        uri.userInfo.isEmpty &&
        uri.port != configuratorPort &&
        uri.path.startsWith('/pi/');
  }

  @override
  State<PluginInspectorDialog> createState() => _PluginInspectorDialogState();
}

class _PluginInspectorDialogState extends State<PluginInspectorDialog> {
  final _client = Injector.get<DroidDeckClient>();
  String? _session;
  String? _url;

  /// Por que não há (ou não há mais) tela.
  String? _message;
  Timer? _watch;

  @override
  void initState() {
    super.initState();
    _open();
  }

  @override
  void dispose() {
    _end();
    super.dispose();
  }

  /// Encerra a sessão no PC (o segredo dela deixa de valer).
  void _end() {
    _watch?.cancel();
    _watch = null;
    final session = _session;
    _session = null;
    if (session != null) _delete(session);
  }

  Future<void> _delete(String session) async {
    try {
      await _client.deleteJson('/api/plugins/inspector/$session');
    } catch (_) {
      // Já tinha acabado, ou o PC saiu do ar: a sessão acaba sozinha.
    }
  }

  Future<void> _open() async {
    try {
      final t = widget.target;
      final data = await _client.postJson('/api/plugins/inspector', {
        'buttonId': t.buttonId,
        'slot': t.slot,
        'plugin': t.plugin,
        'action': t.action,
      });
      final id = data is Map ? data['id'] : null, url = data is Map ? data['url'] : null;
      // Fechado antes de o PC responder: a sessão recém-aberta não fica para trás.
      if (!mounted) {
        if (id is String) _delete(id);
        return;
      }
      if (id is! String ||
          url is! String ||
          !PluginInspectorDialog.isInspectorUrl(url, configuratorPort: Uri.base.port)) {
        if (id is String) _delete(id);
        setState(() => _message = tr('Não deu para abrir a tela de configuração.'));
        return;
      }
      setState(() {
        _session = id;
        _url = url;
      });
      _watch = Timer.periodic(const Duration(seconds: 3), (_) => _check());
    } catch (e) {
      if (!mounted) return;
      final data = e is DioException ? e.response?.data : null;
      setState(() => _message = data is Map && data['error'] is String
          ? data['error'] as String
          : tr('Não deu para abrir a tela de configuração.'));
    }
  }

  /// O PC encerra a sessão quando o plugin reinicia, é desligado ou o botão muda.
  Future<void> _check() async {
    final session = _session;
    if (session == null) return;
    try {
      await _client.getJson('/api/plugins/inspector/$session');
    } catch (e) {
      if (e is DioException && e.response?.statusCode == 404 && mounted && _session == session) {
        _stop(tr('A tela de configuração foi encerrada. Abra de novo para continuar.'));
      }
    }
  }

  void _stop(String message) {
    _end();
    if (mounted) {
      setState(() {
        _url = null;
        _message = message;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final url = _url;
    return Dialog(
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
      clipBehavior: Clip.antiAlias,
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 520, maxHeight: 680),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 12, 8, 4),
              child: Row(
                children: [
                  Expanded(
                    child: Text(widget.title,
                        style: Theme.of(context).textTheme.titleMedium,
                        overflow: TextOverflow.ellipsis),
                  ),
                  IconButton(
                    tooltip: tr('Fechar'),
                    icon: const Icon(Icons.close),
                    onPressed: () => Navigator.of(context).pop(),
                  ),
                ],
              ),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
              child: Text(
                tr('Esta tela é do plugin, não do DroidDeck. O que você mudar nela é salvo '
                    'na hora.'),
                style: TextStyle(fontSize: 12, color: scheme.onSurfaceVariant),
              ),
            ),
            const Divider(height: 1),
            Expanded(
              child: url != null
                  ? widget.frameBuilder(url,
                      onLeftPage: () => _stop(
                          tr('A tela do plugin tentou ir para outra página e foi fechada.')))
                  : Center(
                      child: _message == null
                          ? const CircularProgressIndicator()
                          : Padding(
                              padding: const EdgeInsets.all(24),
                              child: Text(_message!, textAlign: TextAlign.center),
                            ),
                    ),
            ),
          ],
        ),
      ),
    );
  }
}
