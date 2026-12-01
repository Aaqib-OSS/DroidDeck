import 'dart:math';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/stream_deck/actions/editors/action_editor.dart';
import 'package:flutter/material.dart';

import 'plugin_inspector_dialog.dart';
import 'plugin_models.dart';

/// Id de um passo de plugin: o PC usa para dar a cada passo as próprias configurações,
/// mesmo com dois passos iguais ou com a ordem trocada.
String newPluginStepId([Random? random]) {
  const chars = 'abcdefghijklmnopqrstuvwxyz0123456789';
  final r = random ?? Random.secure();
  return List.generate(10, (_) => chars[r.nextInt(chars.length)]).join();
}

/// Os campos de um passo de plugin numa multi-ação: o plugin, a ação (só as que o plugin
/// deixa usar em multi-ações), o estado desejado das ações de vários estados e a tela de
/// configuração do passo. [parameters] é o que vai no passo: {plugin, action, instance,
/// state}.
class PluginStepEditor extends StatelessWidget {
  final Map<String, String> parameters;
  final ValueChanged<Map<String, String>> onChanged;

  /// A lista de plugins do PC; null enquanto carrega ou se não veio.
  final PluginOverview? overview;
  final bool failed;
  final VoidCallback onRetry;

  /// A multi-ação salva no botão: a tela de configuração só abre para um passo salvo.
  final SavedSlot? saved;

  const PluginStepEditor({
    super.key,
    required this.parameters,
    required this.onChanged,
    required this.overview,
    required this.onRetry,
    this.failed = false,
    this.saved,
  });

  static List<PluginActionInfo> actionsFor(PluginInfo plugin) =>
      plugin.selectableActions.where((a) => a.supportedInMultiActions).toList();

  void _set({String? plugin, String? action, int? state}) {
    final next = Map<String, String>.of(parameters);
    next.putIfAbsent('instance', newPluginStepId);
    if (plugin != null && plugin != next['plugin']) {
      next['plugin'] = plugin;
      next.remove('action');
      next.remove('state');
    }
    if (action != null && action != next['action']) {
      next['action'] = action;
      next.remove('state');
      final states = overview?.plugins
              .where((p) => p.id == next['plugin'])
              .firstOrNull
              ?.action(action)
              ?.states ??
          1;
      if (states > 1) next['state'] = '0';
    }
    if (state != null) next['state'] = '$state';
    onChanged(next);
  }

  @override
  Widget build(BuildContext context) {
    final overview = this.overview;
    if (overview == null) {
      if (!failed) {
        return const Padding(
          padding: EdgeInsets.all(8),
          child: Center(child: CircularProgressIndicator()),
        );
      }
      return Row(
        children: [
          Expanded(child: Text(tr('Não deu para pedir a lista de plugins ao PC.'))),
          TextButton(onPressed: onRetry, child: Text(tr('Tentar de novo'))),
        ],
      );
    }

    final pluginId = parameters['plugin'], actionId = parameters['action'];
    final plugins = overview.plugins.where((p) => actionsFor(p).isNotEmpty).toList();
    final plugin = overview.plugins.where((p) => p.id == pluginId).firstOrNull;
    final actions = plugin == null ? <PluginActionInfo>[] : actionsFor(plugin);
    final action = plugin?.action(actionId);
    // O que está salvo continua escolhido, mesmo que o editor não o ofereça.
    final missingPlugin = pluginId != null && !plugins.any((p) => p.id == pluginId);
    final missingAction = actionId != null && !actions.any((a) => a.id == actionId);
    final state = int.tryParse(parameters['state'] ?? '') ?? 0;

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (!overview.enabled)
          EditorHint(tr('Os plugins estão desligados no PC: este passo não faz nada até ligar.')),
        if (plugins.isEmpty && pluginId == null)
          EditorHint(tr('Nenhum plugin instalado com ações para multi-ações.'))
        else
          DropdownButtonFormField<String>(
            key: ValueKey('step_plugin_${pluginId}_${plugins.length}'),
            initialValue: pluginId,
            isDense: true,
            isExpanded: true,
            decoration: InputDecoration(
              labelText: tr('Plugin'),
              border: const OutlineInputBorder(),
            ),
            items: [
              for (final p in plugins)
                DropdownMenuItem(value: p.id, child: Text(p.name, overflow: TextOverflow.ellipsis)),
              if (missingPlugin)
                DropdownMenuItem(
                  value: pluginId,
                  child: Text(plugin?.name ?? tr('{value} (salvo)', {'value': pluginId}),
                      overflow: TextOverflow.ellipsis),
                ),
            ],
            onChanged: (v) => _set(plugin: v),
          ),
        if (pluginId != null) ...[
          const SizedBox(height: 8),
          DropdownButtonFormField<String>(
            key: ValueKey('step_action_${pluginId}_${actionId}_${actions.length}'),
            initialValue: actionId,
            isDense: true,
            isExpanded: true,
            decoration: InputDecoration(
              labelText: tr('Ação do plugin'),
              border: const OutlineInputBorder(),
            ),
            items: [
              for (final a in actions)
                DropdownMenuItem(value: a.id, child: Text(a.name, overflow: TextOverflow.ellipsis)),
              if (missingAction)
                DropdownMenuItem(
                  value: actionId,
                  child: Text(action?.name ?? tr('{value} (salvo)', {'value': actionId}),
                      overflow: TextOverflow.ellipsis),
                ),
            ],
            onChanged: (v) => _set(action: v),
          ),
        ],
        if (action != null && !action.supportedInMultiActions)
          EditorHint(tr('O plugin não deixa usar esta ação em multi-ações: o passo é ignorado.')),
        if (action != null && action.states > 1) ...[
          const SizedBox(height: 8),
          DropdownButtonFormField<int>(
            key: ValueKey('step_state_${actionId}_$state'),
            initialValue: state.clamp(0, action.states - 1),
            isDense: true,
            isExpanded: true,
            decoration: InputDecoration(
              labelText: tr('Estado desejado'),
              helperText: tr('O plugin decide o que fazer com ele.'),
              border: const OutlineInputBorder(),
            ),
            items: [
              for (var i = 0; i < action.states; i++)
                DropdownMenuItem(value: i, child: Text(_stateName(action, i))),
            ],
            onChanged: (v) => _set(state: v),
          ),
        ],
        if (plugin != null && action != null && action.hasPropertyInspector && overview.enabled && plugin.enabled)
          ..._configure(context, plugin, action),
      ],
    );
  }

  static String _stateName(PluginActionInfo action, int index) {
    final name = index < action.stateNames.length ? action.stateNames[index] : '';
    return name.isNotEmpty ? name : tr('Estado {n}', {'n': index + 1});
  }

  List<Widget> _configure(BuildContext context, PluginInfo plugin, PluginActionInfo action) {
    final target = saved == null
        ? null
        : SavedPluginAction.ofStep(saved!, parameters['instance'], plugin.id, action.id);
    if (target == null) {
      return [
        EditorHint(tr('Esta ação tem uma tela de configuração própria. Salve o botão para abri-la.')),
      ];
    }
    return [
      const SizedBox(height: 8),
      OutlinedButton.icon(
        icon: const Icon(Icons.tune),
        label: Text(tr('Configurar ação')),
        onPressed: () => showDialog<void>(
          context: context,
          barrierDismissible: false,
          builder: (_) => PluginInspectorDialog(
            target: target,
            title: '${plugin.name} · ${action.name}',
          ),
        ),
      ),
    ];
  }
}
