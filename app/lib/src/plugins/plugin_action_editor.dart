import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/config/plugins_page.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/action_editor.dart';
import 'package:flutter/material.dart';

import 'plugin_dial.dart';
import 'plugin_hold.dart';
import 'plugin_image.dart';
import 'plugin_inspector_dialog.dart';
import 'plugin_models.dart';

/// Ação de um botão de plugin: o plugin instalado e a ação dele, com ícone e descrição.
/// Vira os parâmetros {plugin, action}. As configurações da própria ação ficam na tela do
/// plugin (o Property Inspector, ver [PluginInspectorDialog]), no configurador do PC.
class PluginActionEditor extends StatefulWidget {
  final ActionEditorArgs args;

  const PluginActionEditor({super.key, required this.args});

  @override
  State<PluginActionEditor> createState() => _PluginActionEditorState();
}

class _PluginActionEditorState extends State<PluginActionEditor> {
  PluginOverview? _overview;
  bool _loading = false;
  bool _failed = false;
  late String? _plugin = widget.args.initial['plugin'];
  late String? _action = widget.args.initial['action'];

  /// O botão é um dial (parâmetro controller=Encoder).
  late bool _dial = _dialAllowed &&
      widget.args.initial[pluginControllerParameter]?.toLowerCase() ==
          pluginEncoderController.toLowerCase();

  /// Dial só no toque do botão: apertar, girar e tocar são todos dele.
  bool get _dialAllowed => widget.args.savedSlot?.slot == 'tap';

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _failed = false;
    });
    try {
      final data = await Injector.get<DroidDeckClient>().getJson('/api/plugins');
      if (mounted) setState(() => _overview = PluginOverview.fromJson(data));
    } catch (_) {
      if (mounted) setState(() => _failed = true);
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  void _emit() => widget.args.onChanged({
        if (_plugin != null) 'plugin': _plugin!,
        if (_action != null) 'action': _action!,
        if (_dial) pluginControllerParameter: pluginEncoderController,
      });

  void _selectPlugin(String id) {
    if (id == _plugin) return;
    setState(() {
      _plugin = id;
      _action = null;
      _dial = false;
    });
    _emit();
  }

  /// O título e a imagem ficam por conta do plugin: nada é sugerido para o botão.
  void _selectAction(String id) {
    final info = _overview?.plugins.where((p) => p.id == _plugin).firstOrNull?.action(id);
    setState(() {
      _action = id;
      // Uma ação que só serve de um jeito escolhe sozinha.
      if (info != null) {
        if (!info.supported) _dial = _dialAllowed && info.dial;
        if (!info.dial) _dial = false;
      }
    });
    _emit();
  }

  void _setDial(bool dial) {
    setState(() => _dial = dial);
    _emit();
  }

  Future<void> _openPlugins() async {
    await Navigator.of(context).push(MaterialPageRoute(builder: (_) => const PluginsPage()));
    if (mounted) _load();
  }

  @override
  Widget build(BuildContext context) {
    final overview = _overview;
    if (overview == null) {
      if (_failed) {
        return _Notice(
          icon: Icons.error_outline,
          text: tr('Não deu para pedir a lista de plugins ao PC.'),
          actionLabel: tr('Tentar de novo'),
          onAction: _load,
        );
      }
      return const Padding(
        padding: EdgeInsets.all(16),
        child: Center(child: CircularProgressIndicator()),
      );
    }

    final plugins = overview.plugins
        .where((p) => p.actionsFor(dialAllowed: _dialAllowed).isNotEmpty)
        .toList();
    final selected = overview.plugins.where((p) => p.id == _plugin).firstOrNull;
    final canManage = !widget.args.remote;

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (!overview.enabled)
          _Notice(
            icon: Icons.extension_off,
            text: tr('Os plugins estão desligados no PC: este botão não faz nada até '
                'ligar.'),
            actionLabel: canManage ? tr('Abrir Plugins') : null,
            onAction: _openPlugins,
          ),
        if (plugins.isEmpty && _plugin == null)
          _Notice(
            icon: Icons.info_outline,
            text: tr('Nenhum plugin instalado com ações para botões.'),
            actionLabel: canManage ? tr('Abrir Plugins') : null,
            onAction: _openPlugins,
          )
        else ...[
          // Folga para o rótulo flutuante do campo não encostar no aviso de cima.
          const SizedBox(height: 8),
          Row(
            children: [
              Expanded(child: _pluginDropdown(plugins, selected)),
              IconButton(
                tooltip: tr('Recarregar a lista'),
                icon: _loading
                    ? const SizedBox(
                        width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
                    : const Icon(Icons.refresh),
                onPressed: _loading ? null : _load,
              ),
            ],
          ),
        ],
        if (_plugin != null && selected == null)
          _Notice(
            icon: Icons.warning_amber_rounded,
            text: tr('O plugin deste botão não está instalado. A escolha fica salva; '
                'instale o plugin de novo ou escolha outra ação.'),
          ),
        if (selected != null) ..._pluginDetails(selected),
        EditorHint(tr('Com o rótulo vazio, o botão mostra o título que o plugin mandar. '
            'Um ícone ou imagem escolhidos por você ficam no lugar da imagem do plugin.')),
        if (_dial) ...[
          EditorHint(tr('Num dial: toque na tela dele ou segure; arraste na vertical para '
              'girar, ou use − e +; o botão do meio aperta. No navegador, as setas e a roda '
              'do mouse giram. Toque longo, toque duplo e dois estados não se aplicam.')),
          if (_canTestDial) _dialTest(),
        ] else ...[
          EditorHint(tr('O plugin recebe a tecla apertada enquanto o dedo estiver no botão. '
              'Com toque longo ou toque duplo no mesmo botão, ele recebe um toque só.')),
          if (_canTestHold)
            Padding(
              padding: const EdgeInsets.only(top: 12),
              child: PluginHoldTestButton(buttonId: widget.args.savedSlot!.buttonId),
            ),
        ],
      ],
    );
  }

  /// O que está no formulário é o que está salvo, e o PC pode rodar.
  bool get _showsSaved {
    final saved = widget.args.savedPlugin;
    return !widget.args.remote &&
        (_overview?.enabled ?? false) &&
        saved != null &&
        saved.plugin == _plugin &&
        saved.action == _action &&
        isDialAction(widget.args.savedSlot?.action) == _dial;
  }

  /// Segurar para testar: no configurador, para o que já está salvo e pode ser segurado.
  bool get _canTestHold => _showsSaved && (widget.args.savedSlot?.holdable ?? false);

  bool get _canTestDial => _showsSaved;

  /// O dial salvo, funcionando, no configurador do PC.
  Widget _dialTest() => Padding(
        padding: const EdgeInsets.only(top: 12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(tr('Teste o dial salvo'),
                style: TextStyle(
                    fontSize: 12, color: Theme.of(context).colorScheme.onSurfaceVariant)),
            const SizedBox(height: 4),
            Center(
              child: SizedBox(
                width: 240,
                height: 180,
                child: PluginDialButton(
                  button: DeckButton(
                    id: widget.args.savedSlot!.buttonId,
                    row: 0,
                    column: 0,
                    action: widget.args.savedSlot!.action,
                  ),
                  // Ativar por leitor de tela: um aperto curto.
                  onTap: () {
                    final press = PluginHoldSender();
                    if (press.start(widget.args.savedSlot!.buttonId)) press.stop();
                  },
                  onLongPress: () {},
                  live: true,
                ),
              ),
            ),
          ],
        ),
      );

  Widget _pluginDropdown(List<PluginInfo> plugins, PluginInfo? selected) {
    final options = [
      ...plugins,
      if (selected != null && !plugins.contains(selected)) selected,
    ];
    return DropdownButtonFormField<String>(
      key: ValueKey('plugin_${_plugin}_${options.length}'),
      initialValue: _plugin,
      isExpanded: true,
      decoration: InputDecoration(
        labelText: tr('Plugin'),
        border: const OutlineInputBorder(),
      ),
      items: [
        for (final p in options)
          DropdownMenuItem(
            value: p.id,
            child: Row(
              children: [
                PluginIconBadge(data: p.icon, size: 24),
                const SizedBox(width: 8),
                Expanded(child: Text(p.name, overflow: TextOverflow.ellipsis)),
              ],
            ),
          ),
        // Plugin salvo que não está mais instalado: continua selecionado.
        if (_plugin != null && selected == null)
          DropdownMenuItem(
            value: _plugin,
            child: Text(tr('{value} (salvo)', {'value': _plugin}),
                overflow: TextOverflow.ellipsis),
          ),
      ],
      onChanged: (v) {
        if (v != null) _selectPlugin(v);
      },
    );
  }

  List<Widget> _pluginDetails(PluginInfo plugin) {
    final scheme = Theme.of(context).colorScheme;
    final action = plugin.action(_action);
    final offered = plugin.actionsFor(dialAllowed: _dialAllowed);
    final actions = [
      ...offered,
      // A ação salva que o editor não ofereceria (escondida pelo plugin).
      if (action != null && !offered.contains(action)) action,
    ];
    return [
      if (_overview!.enabled && !plugin.enabled)
        _Notice(
          icon: Icons.pause_circle_outline,
          text: tr('Este plugin está desativado.'),
        ),
      if (plugin.error != null && (plugin.status == 'failed' || plugin.status == 'unsupported'))
        _Notice(icon: Icons.error_outline, text: plugin.error!),
      const SizedBox(height: 12),
      Text(tr('Ação do plugin'),
          style: TextStyle(fontSize: 12, color: scheme.onSurfaceVariant)),
      const SizedBox(height: 4),
      Material(
        type: MaterialType.transparency,
        child: Container(
          decoration: BoxDecoration(
            border: Border.all(color: scheme.outlineVariant),
            borderRadius: BorderRadius.circular(12),
          ),
          clipBehavior: Clip.antiAlias,
          child: Column(children: [for (final a in actions) _actionTile(a)]),
        ),
      ),
      if (_action != null && action == null)
        _Notice(
          icon: Icons.warning_amber_rounded,
          text: tr('A ação salva "{action}" não existe nesta versão do plugin.',
              {'action': _action}),
        ),
      if (action != null && _dialAllowed && action.supported && action.dial) ...[
        const SizedBox(height: 12),
        SegmentedButton<bool>(
          segments: [
            ButtonSegment(
                value: false, icon: const Icon(Icons.crop_square), label: Text(tr('Tecla'))),
            ButtonSegment(value: true, icon: const Icon(Icons.tune), label: Text(tr('Dial'))),
          ],
          selected: {_dial},
          onSelectionChanged: (v) => _setDial(v.first),
        ),
      ],
      if (action != null && action.hasPropertyInspector) ..._configure(plugin, action),
    ];
  }

  /// A tela de configuração do plugin: só no PC, e só para o que já está salvo no botão.
  List<Widget> _configure(PluginInfo plugin, PluginActionInfo action) {
    if (widget.args.remote) {
      return [
        EditorHint(tr('A tela de configuração desta ação só abre no configurador do PC.')),
      ];
    }
    if (!_overview!.enabled || !plugin.enabled) return const [];
    final saved = widget.args.savedPlugin;
    if (saved == null || saved.plugin != plugin.id || saved.action != action.id) {
      return [
        _Notice(
          icon: Icons.tune,
          text: tr('Esta ação tem uma tela de configuração própria. Salve o botão para '
              'abri-la.'),
        ),
      ];
    }
    return [
      const SizedBox(height: 12),
      OutlinedButton.icon(
        icon: const Icon(Icons.tune),
        label: Text(tr('Configurar ação')),
        onPressed: () => showDialog<void>(
          context: context,
          barrierDismissible: false,
          builder: (_) => PluginInspectorDialog(
            target: saved,
            title: '${plugin.name} · ${action.name}',
          ),
        ),
      ),
    ];
  }

  Widget _actionTile(PluginActionInfo a) {
    final selected = a.id == _action;
    final subtitle = [
      if (a.tooltip != null) a.tooltip!,
      if (_dialAllowed && a.dial)
        a.supported ? tr('Serve de tecla ou de dial') : tr('Só de dial'),
      if (a.hasPropertyInspector) tr('Tem tela de configuração própria'),
    ].join('\n');
    return ListTile(
      dense: true,
      selected: selected,
      selectedTileColor: Theme.of(context).colorScheme.primary.withValues(alpha: 0.14),
      selectedColor: Theme.of(context).colorScheme.onSurface,
      leading: PluginIconBadge(data: a.icon, size: 36),
      title: Text(a.name),
      subtitle: subtitle.isEmpty
          ? null
          : Text(subtitle, maxLines: 3, overflow: TextOverflow.ellipsis),
      trailing: selected
          ? Icon(Icons.check, color: Theme.of(context).colorScheme.primary)
          : null,
      onTap: () => _selectAction(a.id),
    );
  }
}

/// Aviso curto com ícone (e, se houver o que fazer, um botão).
class _Notice extends StatelessWidget {
  final IconData icon;
  final String text;
  final String? actionLabel;
  final VoidCallback? onAction;

  const _Notice({required this.icon, required this.text, this.actionLabel, this.onAction});

  @override
  Widget build(BuildContext context) => Container(
        margin: const EdgeInsets.only(top: 8, bottom: 4),
        padding: const EdgeInsets.all(10),
        decoration: BoxDecoration(
          color: Colors.amber.withValues(alpha: 0.12),
          border: Border.all(color: Colors.amber.withValues(alpha: 0.5)),
          borderRadius: BorderRadius.circular(8),
        ),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(icon, size: 20),
                const SizedBox(width: 8),
                Expanded(child: Text(text, style: const TextStyle(fontSize: 12))),
              ],
            ),
            if (actionLabel != null)
              Align(
                alignment: Alignment.centerRight,
                child: TextButton(onPressed: onAction, child: Text(actionLabel!)),
              ),
          ],
        ),
      );
}
