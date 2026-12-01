import 'dart:async';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/plugins/plugin_image.dart';
import 'package:droiddeck/src/plugins/plugin_models.dart';
import 'package:droiddeck/src/stream_deck/actions/action_catalog.dart';
import 'package:droiddeck/src/stream_deck/backup/backup_file.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

/// Plugins do Stream Deck (experimental): ligar o recurso, instalar e cuidar de cada um.
/// Só existe no configurador do PC; o PC também recusa (403) o pedido de outro aparelho.
class PluginsPage extends StatefulWidget {
  /// Os testes forçam; no app vale [WebMode.configurator].
  final bool? configurator;

  /// Os testes trocam o seletor de arquivo do navegador.
  final Future<List<int>?> Function()? pickFile;

  const PluginsPage({super.key, this.configurator, this.pickFile});

  @override
  State<PluginsPage> createState() => _PluginsPageState();
}

class _PluginsPageState extends State<PluginsPage> {
  PluginOverview? _overview;
  String? _loadError;
  bool _loading = false;

  /// Uma mudança em andamento: os controles esperam.
  bool _busy = false;
  Timer? _poll;

  bool get _allowed => widget.configurator ?? WebMode.configurator;
  DroidDeckClient get _client => Injector.get<DroidDeckClient>();

  @override
  void initState() {
    super.initState();
    if (!_allowed) return;
    _load();
    // O status muda sozinho (iniciando, rodando, caiu): relê de tempos em tempos.
    _poll = Timer.periodic(const Duration(seconds: 3), (_) {
      if (!_busy && (_overview?.enabled ?? false)) _load();
    });
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  Future<void> _load() async {
    if (_loading) return;
    _loading = true;
    try {
      final overview = PluginOverview.fromJson(await _client.getJson('/api/plugins'));
      if (!mounted) return;
      setState(() {
        _overview = overview;
        _loadError = null;
      });
    } catch (e) {
      if (mounted && _overview == null) setState(() => _loadError = _errorText(e));
    } finally {
      _loading = false;
    }
  }

  static String _errorText(Object e) {
    if (e is DioException) {
      final data = e.response?.data;
      if (data is Map && data['error'] is String) return data['error'] as String;
      if (e.response == null) return tr('O PC não respondeu.');
      if (e.response!.statusCode == 404) {
        return tr('Não encontrado no PC. Atualize a página e confira a versão do DroidDeck.');
      }
    }
    return friendlyError(e);
  }

  void _say(String message) => ScaffoldMessenger.of(context)
    ..hideCurrentSnackBar()
    ..showSnackBar(SnackBar(content: Text(message)));

  /// Faz uma mudança no PC, mostra o resultado e relê a lista. [job] devolve o aviso.
  Future<void> _run(Future<String?> Function() job) async {
    setState(() => _busy = true);
    try {
      final message = await job();
      if (message != null && mounted) _say(message);
    } catch (e) {
      if (mounted) _say(_errorText(e));
    } finally {
      if (mounted) {
        // Uma releitura começada antes da mudança traria o estado antigo.
        _loading = false;
        await _load();
      }
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _setFeature(bool enabled) async {
    if (enabled) {
      final ok = await showDialog<bool>(context: context, builder: (_) => const _EnableDialog());
      if (ok != true || !mounted) return;
    }
    await _run(() async {
      await _client.putJson('/api/plugins/settings', {'enabled': enabled});
      // O tipo "plugin" entra ou sai do editor de botões.
      ActionCatalog.instance.load(force: true);
      return null;
    });
  }

  Future<void> _install() async {
    // Fora do _run: cancelar o seletor do navegador pode nunca responder, e a tela
    // ficaria travada.
    final bytes = await (widget.pickFile?.call() ??
        pickBackupFile(accept: '.streamDeckPlugin'));
    if (bytes == null || !mounted) return;
    await _run(() async {
      final plugin = PluginInfo.fromJson(await _client.installPlugin(bytes));
      ActionCatalog.instance.load(force: true);
      return tr('Plugin "{name}" instalado.', {'name': plugin.name});
    });
  }

  Future<void> _setPlugin(PluginInfo plugin, bool enabled) => _run(() async {
        await _client.putJson(_path(plugin), {'enabled': enabled});
        return null;
      });

  Future<void> _restart(PluginInfo plugin) => _run(() async {
        await _client.postJson('${_path(plugin)}/restart');
        return tr('Plugin "{name}" reiniciado.', {'name': plugin.name});
      });

  Future<void> _uninstall(PluginInfo plugin) async {
    final scheme = Theme.of(context).colorScheme;
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(tr('Desinstalar {name}?', {'name': plugin.name})),
        content: SizedBox(
          width: 420,
          child: Text([
            tr('As configurações guardadas deste plugin no PC são apagadas, inclusive '
                'logins em contas. Não dá para desfazer.'),
            if (plugin.buttons > 0)
              tr('{n} botão(ões) do deck usa(m) este plugin: eles continuam nos perfis, '
                  'mas param de funcionar.', {'n': plugin.buttons}),
          ].join('\n\n')),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: Text(tr('Cancelar'))),
          FilledButton(
            style: FilledButton.styleFrom(
                backgroundColor: scheme.error, foregroundColor: scheme.onError),
            onPressed: () => Navigator.pop(ctx, true),
            child: Text(tr('Desinstalar')),
          ),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    await _run(() async {
      await _client.deleteJson(_path(plugin));
      ActionCatalog.instance.load(force: true);
      return tr('Plugin "{name}" desinstalado.', {'name': plugin.name});
    });
  }

  Future<void> _installProfile(PluginInfo plugin, PluginProfileInfo profile) => _run(() async {
        await _client.postJson('${_path(plugin)}/profiles', {'name': profile.name});
        return tr('Perfil "{name}" instalado. Ele está na lista de perfis do deck.',
            {'name': profile.name.split('/').last});
      });

  static String _path(PluginInfo plugin) => '/api/plugins/${Uri.encodeComponent(plugin.id)}';

  void _showLogs(PluginInfo plugin) => showDialog<void>(
        context: context,
        builder: (_) => _LogsDialog(name: plugin.name, path: '${_path(plugin)}/logs'),
      );

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: Text(tr('Plugins (experimental)'))),
      body: _body(context),
    );
  }

  Widget _body(BuildContext context) {
    if (!_allowed) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Text(
            tr('Plugins só podem ser gerenciados no configurador do PC (http://localhost:4787).'),
            textAlign: TextAlign.center,
          ),
        ),
      );
    }
    final overview = _overview;
    if (overview == null) {
      if (_loadError == null) return const Center(child: CircularProgressIndicator());
      return Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_loadError!, textAlign: TextAlign.center),
            const SizedBox(height: 12),
            OutlinedButton(onPressed: _load, child: Text(tr('Tentar de novo'))),
          ],
        ),
      );
    }

    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(fontSize: 13, color: scheme.onSurfaceVariant, height: 1.4);
    return Column(
      children: [
        SizedBox(height: 4, child: _busy ? const LinearProgressIndicator() : null),
        Expanded(
          child: SingleChildScrollView(
            padding: const EdgeInsets.fromLTRB(16, 12, 16, 32),
            child: Center(
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 720),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Text(
                      tr('Recurso experimental: roda plugins de Stream Deck (.streamDeckPlugin) '
                          'que você já tem. Não há garantia de que um plugin funcione.'),
                      style: muted,
                    ),
                    const SizedBox(height: 12),
                    const _TrustWarning(),
                    const SizedBox(height: 8),
                    SwitchListTile(
                      contentPadding: EdgeInsets.zero,
                      title: Text(tr('Ativar plugins (experimental)')),
                      subtitle: Text(overview.enabled
                          ? tr('Ligado. Um plugin só roda enquanto um botão salvo usa ele.')
                          : tr('Desligado. Nenhum plugin roda.')),
                      value: overview.enabled,
                      onChanged: _busy ? null : _setFeature,
                    ),
                    const Divider(),
                    if (overview.enabled) ...[
                      _nodeLine(overview, muted),
                      const SizedBox(height: 12),
                      Align(
                        alignment: Alignment.centerLeft,
                        child: FilledButton.icon(
                          onPressed: _busy ? null : _install,
                          icon: const Icon(Icons.upload_file),
                          label: Text(tr('Instalar de um arquivo')),
                        ),
                      ),
                      const SizedBox(height: 16),
                    ],
                    if (overview.plugins.isEmpty)
                      Padding(
                        padding: const EdgeInsets.symmetric(vertical: 24),
                        child: Text(
                          overview.enabled
                              ? tr('Nenhum plugin instalado. Escolha um arquivo .streamDeckPlugin.')
                              : tr('Ative os plugins para instalar um.'),
                          textAlign: TextAlign.center,
                          style: muted,
                        ),
                      ),
                    for (final plugin in overview.plugins)
                      _PluginCard(
                        plugin: plugin,
                        featureOn: overview.enabled,
                        lacksNode: overview.lacksNode(plugin),
                        onEnabled: _busy ? null : (v) => _setPlugin(plugin, v),
                        onRestart: _busy || !overview.enabled || !plugin.enabled
                            ? null
                            : () => _restart(plugin),
                        onLogs: () => _showLogs(plugin),
                        onUninstall: _busy ? null : () => _uninstall(plugin),
                        onInstallProfile: _busy || !overview.enabled
                            ? null
                            : (profile) => _installProfile(plugin, profile),
                      ),
                  ],
                ),
              ),
            ),
          ),
        ),
      ],
    );
  }

  Widget _nodeLine(PluginOverview overview, TextStyle muted) {
    final node = overview.node;
    final found = node?.found ?? false;
    return Row(
      children: [
        Icon(found ? Icons.check_circle_outline : Icons.info_outline,
            size: 18, color: muted.color),
        const SizedBox(width: 8),
        Expanded(
          child: Text(
            found
                ? tr('Node.js {version} encontrado no PC.', {'version': node?.version ?? ''})
                : tr('Node.js não encontrado no PC. Plugins feitos em Node.js precisam dele '
                    '(nodejs.org); o DroidDeck não baixa.'),
            style: muted,
          ),
        ),
      ],
    );
  }
}

/// O aviso que fica sempre na tela: o que é rodar um plugin.
class _TrustWarning extends StatelessWidget {
  const _TrustWarning();

  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(
          color: Colors.amber.withValues(alpha: 0.12),
          border: Border.all(color: Colors.amber.withValues(alpha: 0.55)),
          borderRadius: BorderRadius.circular(12),
        ),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const Icon(Icons.warning_amber_rounded),
            const SizedBox(width: 10),
            Expanded(
              child: Text(
                tr('Um plugin é um programa de terceiros que roda no seu PC com todas as '
                    'permissões do seu usuário do Windows: pode ler e apagar arquivos e usar '
                    'a internet. Instale só o que você confia.'),
                style: const TextStyle(height: 1.4),
              ),
            ),
          ],
        ),
      );
}

/// Confirmação antes de ligar o recurso.
class _EnableDialog extends StatelessWidget {
  const _EnableDialog();

  Widget _point(IconData icon, String text) => Padding(
        padding: const EdgeInsets.only(bottom: 12),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Icon(icon, size: 20),
            const SizedBox(width: 10),
            Expanded(child: Text(text, style: const TextStyle(height: 1.4))),
          ],
        ),
      );

  @override
  Widget build(BuildContext context) => AlertDialog(
        title: Text(tr('Ativar plugins (experimental)?')),
        content: SizedBox(
          width: 460,
          child: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                _point(
                    Icons.warning_amber_rounded,
                    tr('Um plugin é um programa de terceiros e roda com todas as permissões do '
                        'seu usuário do Windows. O DroidDeck não revisa nem isola o que ele '
                        'faz. Instale só plugins de quem você confia.')),
                _point(
                    Icons.science_outlined,
                    tr('É experimental: não há promessa de compatibilidade. Um plugin pode não '
                        'funcionar, ou parar de funcionar numa atualização.')),
                _point(
                    Icons.gavel_outlined,
                    tr('Itens do Elgato Marketplace não têm suporte: os termos da Elgato '
                        'restringem o uso deles em outros aplicativos. Siga a licença de cada '
                        'plugin. O DroidDeck não é afiliado à Elgato.')),
              ],
            ),
          ),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: Text(tr('Cancelar'))),
          FilledButton(
              onPressed: () => Navigator.pop(context, true), child: Text(tr('Ativar plugins'))),
        ],
      );
}

class _PluginCard extends StatelessWidget {
  final PluginInfo plugin;
  final bool featureOn;
  final bool lacksNode;
  final ValueChanged<bool>? onEnabled;
  final VoidCallback? onRestart;
  final VoidCallback onLogs;
  final VoidCallback? onUninstall;
  final ValueChanged<PluginProfileInfo>? onInstallProfile;

  const _PluginCard({
    required this.plugin,
    required this.featureOn,
    required this.lacksNode,
    required this.onEnabled,
    required this.onRestart,
    required this.onLogs,
    required this.onUninstall,
    required this.onInstallProfile,
  });

  static (IconData, String, Color?) _status(String status, ColorScheme scheme) =>
      switch (status) {
        'running' => (Icons.play_circle_outline, tr('Rodando'), Colors.green),
        'starting' => (Icons.hourglass_top, tr('Iniciando'), Colors.amber),
        'stopped' => (Icons.pause_circle_outline, tr('Parado'), null),
        'failed' => (Icons.error_outline, tr('Falhou'), scheme.error),
        'unsupported' => (Icons.block, tr('Não suportado'), scheme.error),
        _ => (Icons.power_settings_new, tr('Desativado'), null),
      };

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(fontSize: 12, color: scheme.onSurfaceVariant, height: 1.35);
    final (icon, word, color) = _status(plugin.status, scheme);
    final settings = plugin.selectableActions.where((a) => a.hasPropertyInspector).length;

    Widget line(IconData i, String text, {Color? tint}) => Padding(
          padding: const EdgeInsets.only(top: 6),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Icon(i, size: 16, color: tint ?? scheme.onSurfaceVariant),
              const SizedBox(width: 6),
              Expanded(child: Text(text, style: muted.copyWith(color: tint))),
            ],
          ),
        );

    return Card(
      margin: const EdgeInsets.only(bottom: 12),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 14, 12, 8),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                PluginIconBadge(data: plugin.icon, size: 48),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(plugin.name,
                          style: Theme.of(context)
                              .textTheme
                              .titleMedium
                              ?.copyWith(fontWeight: FontWeight.w700)),
                      Text(
                        [
                          if (plugin.version.isNotEmpty)
                            tr('Versão {version}', {'version': plugin.version}),
                          if (plugin.author.isNotEmpty) plugin.author,
                        ].join(' · '),
                        style: muted,
                      ),
                      const SizedBox(height: 4),
                      Wrap(
                        spacing: 12,
                        crossAxisAlignment: WrapCrossAlignment.center,
                        children: [
                          Row(mainAxisSize: MainAxisSize.min, children: [
                            Icon(icon, size: 16, color: color ?? scheme.onSurfaceVariant),
                            const SizedBox(width: 4),
                            Text(word,
                                style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600)),
                          ]),
                          Text(tr('Botões que usam: {n}', {'n': plugin.buttons}), style: muted),
                        ],
                      ),
                    ],
                  ),
                ),
                Semantics(
                  label: tr('Ativar o plugin {name}', {'name': plugin.name}),
                  child: Switch(value: plugin.enabled, onChanged: onEnabled),
                ),
              ],
            ),
            if (plugin.description.isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(plugin.description,
                    maxLines: 3, overflow: TextOverflow.ellipsis, style: muted),
              ),
            if (plugin.error != null) line(Icons.error_outline, plugin.error!, tint: scheme.error),
            if (plugin.runtime == 'node' && plugin.requiredNode != null)
              line(
                lacksNode ? Icons.warning_amber_rounded : Icons.memory,
                lacksNode
                    ? tr('Precisa do Node.js {version} ou mais novo, que o PC não tem. Instale '
                        'de nodejs.org e reinicie o plugin.', {'version': plugin.requiredNode})
                    : tr('Usa o Node.js {version} ou mais novo.', {'version': plugin.requiredNode}),
                tint: lacksNode ? scheme.error : null,
              ),
            if (featureOn && plugin.enabled && plugin.status == 'stopped' && plugin.buttons == 0)
              line(Icons.info_outline,
                  tr('Ele liga quando um botão salvo usar uma ação dele.')),
            if (settings > 0)
              line(
                  Icons.tune,
                  tr('{n} ação(ões) com tela de configuração própria: abra pelo editor do '
                      'botão, no PC.', {'n': settings})),
            if (plugin.profiles.isNotEmpty) ...[
              line(
                  Icons.dashboard_customize_outlined,
                  tr('Perfis que vêm com o plugin. Instalar cria perfis novos no deck; só ficam '
                      'as ações deste plugin e a navegação entre as páginas dele.')),
              for (final profile in plugin.profiles)
                Padding(
                  padding: const EdgeInsets.only(top: 4, left: 22),
                  child: Row(
                    children: [
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(profile.name, style: const TextStyle(fontSize: 13)),
                            if (profile.requested)
                              Text(tr('O plugin pediu para abrir este perfil.'),
                                  style: muted.copyWith(color: scheme.primary)),
                          ],
                        ),
                      ),
                      if (profile.installed)
                        Text(tr('Instalado'), style: muted)
                      else
                        TextButton(
                          onPressed: onInstallProfile == null
                              ? null
                              : () => onInstallProfile!(profile),
                          child: Text(tr('Instalar perfil')),
                        ),
                    ],
                  ),
                ),
            ],
            Wrap(
              alignment: WrapAlignment.end,
              spacing: 4,
              children: [
                TextButton.icon(
                  onPressed: onRestart,
                  icon: const Icon(Icons.restart_alt, size: 18),
                  label: Text(tr('Reiniciar')),
                ),
                TextButton.icon(
                  onPressed: onLogs,
                  icon: const Icon(Icons.article_outlined, size: 18),
                  label: Text(tr('Logs')),
                ),
                TextButton.icon(
                  onPressed: onUninstall,
                  style: TextButton.styleFrom(foregroundColor: scheme.error),
                  icon: const Icon(Icons.delete_outline, size: 18),
                  label: Text(tr('Desinstalar')),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

/// Linhas recentes do DroidDeck e do processo, e o fim do log do próprio plugin.
class _LogsDialog extends StatefulWidget {
  final String name;
  final String path;

  const _LogsDialog({required this.name, required this.path});

  @override
  State<_LogsDialog> createState() => _LogsDialogState();
}

class _LogsDialogState extends State<_LogsDialog> {
  List<String>? _lines;
  List<String> _pluginLog = const [];
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final data = await Injector.get<DroidDeckClient>().getJson(widget.path) as Map;
      if (!mounted) return;
      setState(() {
        _lines = [for (final l in data['lines'] as List? ?? const []) '$l'];
        _pluginLog = [for (final l in data['pluginLog'] as List? ?? const []) '$l'];
        _error = null;
      });
    } catch (e) {
      if (mounted) setState(() => _error = _PluginsPageState._errorText(e));
    }
  }

  String get _all => [
        '--- DroidDeck ---',
        ...?_lines,
        '--- plugin ---',
        ..._pluginLog,
      ].join('\n');

  Widget _section(String title, List<String> lines) => Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(title, style: const TextStyle(fontWeight: FontWeight.w700)),
          const SizedBox(height: 4),
          Container(
            padding: const EdgeInsets.all(10),
            decoration: BoxDecoration(
              color: Theme.of(context).colorScheme.surfaceContainerHighest,
              borderRadius: BorderRadius.circular(8),
            ),
            child: SelectableText(
              lines.isEmpty ? tr('Nada ainda.') : lines.join('\n'),
              style: const TextStyle(fontFamily: 'monospace', fontSize: 12, height: 1.4),
            ),
          ),
          const SizedBox(height: 12),
        ],
      );

  @override
  Widget build(BuildContext context) => AlertDialog(
        title: Text(tr('Logs de {name}', {'name': widget.name})),
        content: SizedBox(
          width: 720,
          height: 460,
          child: _error != null
              ? Center(child: Text(_error!))
              : _lines == null
                  ? const Center(child: CircularProgressIndicator())
                  : SingleChildScrollView(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: [
                          Text(
                            tr('Os logs podem ter dados das suas contas: confira antes de '
                                'compartilhar.'),
                            style: const TextStyle(fontSize: 12),
                          ),
                          const SizedBox(height: 12),
                          _section(tr('DroidDeck e saída do processo'), _lines!),
                          _section(tr('Log gravado pelo plugin'), _pluginLog),
                        ],
                      ),
                    ),
        ),
        actions: [
          TextButton.icon(
            onPressed: _lines == null
                ? null
                : () => Clipboard.setData(ClipboardData(text: _all)),
            icon: const Icon(Icons.copy, size: 18),
            label: Text(tr('Copiar')),
          ),
          TextButton.icon(
            onPressed: _load,
            icon: const Icon(Icons.refresh, size: 18),
            label: Text(tr('Atualizar')),
          ),
          TextButton(onPressed: () => Navigator.pop(context), child: Text(tr('Fechar'))),
        ],
      );
}
