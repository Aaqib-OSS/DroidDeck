/// Modelos dos plugins do Stream Deck (experimental): o que GET /api/plugins devolve e o
/// visual ao vivo de cada tecla (eventos ReceivePlugin*). Ver a referência da API.
library;

import 'dart:convert';

import 'package:droiddeck/core/core.dart';

import 'plugin_dial_models.dart';

export 'plugin_dial_models.dart';

/// Tipo de ação dos botões de plugin.
const pluginActionType = 'plugin';

bool isPluginAction(DeckAction? action) => action?.type.toLowerCase() == pluginActionType;

/// O botão usa um plugin em algum gesto (ou no estado ligado), direto ou num passo de
/// multi-ação?
bool usesPlugin(DeckButton button) => [
      button.action,
      button.longPressAction,
      button.doubleTapAction,
      if (button.toggle) button.activeAction,
    ].any((a) => isPluginAction(a) || _hasPluginStep(a));

bool _hasPluginStep(DeckAction? action) {
  if (action?.type != 'multi') return false;
  try {
    final steps = jsonDecode(action!.parameters['steps'] ?? '[]') as List;
    return steps.any((s) => s is Map && '${s['type']}'.toLowerCase() == pluginActionType);
  } catch (_) {
    return false;
  }
}

/// O botão pode ser segurado de verdade (keyDown ao encostar, keyUp ao soltar)? Só quando
/// tudo o que o toque roda é de plugin e não há toque longo nem toque duplo para
/// distinguir. Um dial sempre pode. A mesma regra do PC (PluginHoldService.CanHold).
bool canHoldPlugin(DeckButton button) =>
    isDialButton(button) ||
    button.longPressAction == null &&
        button.doubleTapAction == null &&
        isPluginAction(button.action) &&
        (!button.toggle || button.activeAction == null || isPluginAction(button.activeAction));

/// De qual gesto vem a cara do botão: 'active' num botão de dois estados ligado cuja ação
/// do estado ligado é de plugin; 'tap' se o toque é de plugin; null = o botão tem a cara
/// normal do tipo dele.
String? pluginFaceSlot(DeckButton button, {required bool on}) {
  if (on && button.toggle && isPluginAction(button.activeAction)) return 'active';
  return isPluginAction(button.action) ? 'tap' : null;
}

Map<String, dynamic>? _map(Object? value) =>
    value is Map ? value.map((k, v) => MapEntry('$k', v)) : null;

String? _text(Object? value) => value is String && value.isNotEmpty ? value : null;

int? _int(Object? value) => value is num && value.isFinite ? value.toInt() : null;

enum PluginKeyStatus {
  running,
  starting,
  stopped,
  failed,
  unavailable;

  /// Status que este app não conhece conta como indisponível.
  static PluginKeyStatus parse(Object? value) =>
      values.firstWhere((s) => s.name == value, orElse: () => unavailable);
}

enum PluginTitleAlignment { top, middle, bottom }

/// Como uma tecla de plugin aparece agora. Nunca é gravado no perfil.
class PluginLook {
  final String plugin;
  final String action;

  /// Título do plugin (ou o padrão do manifest). O rótulo do usuário vale mais.
  final String? title;

  /// Data URI. Conteúdo de terceiros: só é desenhado, nunca buscado na rede.
  final String? image;
  final int state;
  final bool showTitle;
  final PluginTitleAlignment titleAlignment;

  /// "#RRGGBB", como veio do manifest.
  final String? titleColor;

  /// Tamanho do título numa tecla de 72 px.
  final int? fontSize;
  final PluginKeyStatus status;

  /// A tela, num dial que está rodando.
  final PluginDialLook? dial;

  const PluginLook({
    this.plugin = '',
    this.action = '',
    this.title,
    this.image,
    this.state = 0,
    this.showTitle = true,
    this.titleAlignment = PluginTitleAlignment.bottom,
    this.titleColor,
    this.fontSize,
    this.status = PluginKeyStatus.running,
    this.dial,
  });

  static PluginLook? fromJson(Object? json) {
    final j = _map(json);
    if (j == null) return null;
    return PluginLook(
      plugin: _text(j['plugin']) ?? '',
      action: _text(j['action']) ?? '',
      title: _text(j['title']),
      image: _text(j['image']),
      state: _int(j['state']) ?? 0,
      showTitle: j['showTitle'] != false,
      titleAlignment: PluginTitleAlignment.values.firstWhere(
          (a) => a.name == '${j['titleAlignment']}'.toLowerCase(),
          orElse: () => PluginTitleAlignment.bottom),
      titleColor: _text(j['titleColor']),
      fontSize: _int(j['fontSize']),
      status: PluginKeyStatus.parse(j['status']),
      dial: PluginDialLook.fromJson(j['dial']),
    );
  }

  @override
  bool operator ==(Object other) =>
      other is PluginLook &&
      other.plugin == plugin &&
      other.action == action &&
      other.title == title &&
      other.image == image &&
      other.state == state &&
      other.showTitle == showTitle &&
      other.titleAlignment == titleAlignment &&
      other.titleColor == titleColor &&
      other.fontSize == fontSize &&
      other.status == status &&
      other.dial == dial;

  @override
  int get hashCode => Object.hash(plugin, action, title, image, state, showTitle,
      titleAlignment, titleColor, fontSize, status, dial);
}

/// showOk / showAlert de um plugin: um sinal passageiro sobre a tecla.
class PluginFeedback {
  final String buttonId;
  final String slot;
  final bool ok;

  const PluginFeedback(this.buttonId, this.slot, {required this.ok});

  static PluginFeedback? fromJson(Object? json) {
    final j = _map(json);
    final id = _text(j?['buttonId']);
    final kind = j?['kind'];
    if (id == null || (kind != 'ok' && kind != 'alert')) return null;
    return PluginFeedback(id, _text(j?['slot']) ?? 'tap', ok: kind == 'ok');
  }
}

class PluginActionInfo {
  final String id;
  final String name;
  final String? tooltip;
  final String? icon;

  /// False em ações que só existem para dials.
  final bool supported;

  /// Pode ser colocada num dial (um PC antigo não diz: false).
  final bool dial;
  final bool hasPropertyInspector;

  /// False em ações que o plugin não deixa usar dentro de multi-ações.
  final bool supportedInMultiActions;

  /// Quantos estados a ação tem, e o nome que o plugin deu a cada um ('' = sem nome).
  final int states;
  final List<String> stateNames;

  /// False em ações que o plugin esconde do editor.
  final bool listed;

  const PluginActionInfo({
    required this.id,
    required this.name,
    this.tooltip,
    this.icon,
    this.supported = true,
    this.dial = false,
    this.hasPropertyInspector = false,
    this.listed = true,
    this.supportedInMultiActions = true,
    this.states = 1,
    this.stateNames = const [],
  });

  /// Pode ser escolhida como tecla.
  bool get selectable => supported && listed;

  /// Pode ser escolhida num lugar: com [dialAllowed], vale também a que só é de dial.
  bool selectableWith({required bool dialAllowed}) =>
      listed && (supported || (dialAllowed && dial));

  static PluginActionInfo fromJson(Map<String, dynamic> j) => PluginActionInfo(
        id: '${j['id'] ?? ''}',
        name: _text(j['name']) ?? '${j['id'] ?? ''}',
        tooltip: _text(j['tooltip']),
        icon: _text(j['icon']),
        supported: j['supported'] != false,
        dial: j['dial'] == true,
        hasPropertyInspector: j['hasPropertyInspector'] == true,
        listed: j['listed'] != false,
        supportedInMultiActions: j['supportedInMultiActions'] != false,
        states: (j['states'] as num?)?.toInt() ?? 1,
        stateNames: [for (final n in j['stateNames'] as List? ?? const []) '$n'],
      );
}

/// Um perfil que vem com o plugin (manifest "Profiles").
class PluginProfileInfo {
  final String name;
  final bool installed;

  /// O plugin pediu para trocar para ele e ele não estava instalado.
  final bool requested;

  const PluginProfileInfo({required this.name, this.installed = false, this.requested = false});

  static PluginProfileInfo fromJson(Map<String, dynamic> j) => PluginProfileInfo(
        name: '${j['name'] ?? ''}',
        installed: j['installed'] == true,
        requested: j['requested'] == true,
      );
}

class PluginInfo {
  final String id;
  final String name;
  final String version;
  final String author;
  final String description;

  /// 'node', 'native' ou null (não deu para ler o manifest).
  final String? runtime;
  final int? requiredNode;
  final bool enabled;

  /// disabled, stopped, starting, running, failed ou unsupported.
  final String status;
  final String? error;
  final int buttons;
  final String? icon;
  final List<PluginActionInfo> actions;
  final List<PluginProfileInfo> profiles;

  const PluginInfo({
    required this.id,
    required this.name,
    this.version = '',
    this.author = '',
    this.description = '',
    this.runtime,
    this.requiredNode,
    this.enabled = true,
    this.status = 'stopped',
    this.error,
    this.buttons = 0,
    this.icon,
    this.actions = const [],
    this.profiles = const [],
  });

  List<PluginActionInfo> get selectableActions =>
      actions.where((a) => a.selectable).toList();

  List<PluginActionInfo> actionsFor({required bool dialAllowed}) =>
      actions.where((a) => a.selectableWith(dialAllowed: dialAllowed)).toList();

  PluginActionInfo? action(String? id) {
    for (final a in actions) {
      if (a.id == id) return a;
    }
    return null;
  }

  static PluginInfo fromJson(Map<String, dynamic> j) => PluginInfo(
        id: '${j['id'] ?? ''}',
        name: _text(j['name']) ?? '${j['id'] ?? ''}',
        version: _text(j['version']) ?? '',
        author: _text(j['author']) ?? '',
        description: _text(j['description']) ?? '',
        runtime: _text(j['runtime']),
        requiredNode: _int(j['requiredNode']),
        enabled: j['enabled'] != false,
        status: _text(j['status']) ?? 'stopped',
        error: _text(j['error']),
        buttons: _int(j['buttons']) ?? 0,
        icon: _text(j['icon']),
        actions: [
          for (final a in j['actions'] as List? ?? const [])
            if (_map(a) case final m?) PluginActionInfo.fromJson(m),
        ],
        profiles: [
          for (final p in j['profiles'] as List? ?? const [])
            if (_map(p) case final m?) PluginProfileInfo.fromJson(m),
        ],
      );
}

class PluginNodeInfo {
  final bool found;
  final String? version;

  const PluginNodeInfo({required this.found, this.version});

  /// Versão principal ("v24.1.0" → 24).
  int? get major => int.tryParse(RegExp(r'\d+').firstMatch(version ?? '')?[0] ?? '');
}

class PluginOverview {
  final bool enabled;

  /// Null com o recurso desligado: o PC nem procura o Node.
  final PluginNodeInfo? node;
  final List<PluginInfo> plugins;

  const PluginOverview({this.enabled = false, this.node, this.plugins = const []});

  /// O Node do PC não serve para este plugin?
  bool lacksNode(PluginInfo plugin) {
    final n = node;
    if (n == null || plugin.runtime != 'node') return false;
    if (!n.found) return true;
    final required = plugin.requiredNode, installed = n.major;
    return required != null && installed != null && installed < required;
  }

  factory PluginOverview.fromJson(Object? json) {
    final j = _map(json) ?? const {};
    final node = _map(j['node']);
    return PluginOverview(
      enabled: j['enabled'] == true,
      node: node == null
          ? null
          : PluginNodeInfo(found: node['found'] == true, version: _text(node['version'])),
      plugins: [
        for (final p in j['plugins'] as List? ?? const [])
          if (_map(p) case final m?) PluginInfo.fromJson(m),
      ],
    );
  }
}
