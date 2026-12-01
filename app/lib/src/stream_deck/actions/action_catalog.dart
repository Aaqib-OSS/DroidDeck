import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/plugins/plugin_models.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:droiddeck/src/stream_deck/actions/action_schema.dart';

/// Tipos de ação que o PC conectado aceita. Carregado uma vez por sessão do PC;
/// enquanto não chega (ou se o PC é antigo), vale o catálogo embutido.
class ActionCatalog {
  ActionCatalog._();
  static final instance = ActionCatalog._();

  final schemas = signal<List<ActionSchema>>(fallbackActionCatalog);
  Future<void>? _loading;

  /// Idioma em que o catálogo foi buscado: o PC manda os textos traduzidos.
  String? _language;

  /// Só a busca mais nova vale (uma recarga pode passar por cima de outra no meio).
  int _generation = 0;

  /// O catálogo em uso veio do PC (e não é o embutido).
  bool _fromPc = false;

  /// Busca o catálogo no PC. Chamadas repetidas reaproveitam a primeira; trocar o
  /// idioma do app busca de novo.
  Future<void> load({bool force = false}) {
    final language = AppLanguage.current.value;
    if (force || language != _language) _loading = null;
    _language = language;
    return _loading ??= _fetch(++_generation);
  }

  /// O tipo "plugin" só existe com os plugins ligados no PC: se o catálogo não bate com
  /// o que o PC acabou de dizer, busca de novo.
  void syncPlugins(bool enabled) {
    if (_fromPc && (find(pluginActionType) != null) != enabled) load(force: true);
  }

  Future<void> _fetch(int generation) async {
    try {
      final raw = await Injector.get<DroidDeckClient>().getActionSchema();
      final list = raw.map(ActionSchema.fromJson).where((s) => s.type.isNotEmpty).toList();
      if (list.isEmpty || generation != _generation) return;
      schemas.value = list;
      _fromPc = true;

      // Estados ao vivo dos provedores (timers etc.) passam a ser ouvidos.
      final signalR = Injector.get<SignalRService>();
      final client = Injector.get<DroidDeckClient>();
      for (final s in list) {
        // O visual das teclas de plugin chega ao conectar, num tratamento próprio.
        if (s.stateEvent == null || s.stateEvent == 'ReceivePluginState') continue;
        signalR.listenState(s.stateEvent!);
        // O PC manda o estado ao conectar, antes de o handler existir: busca uma vez.
        if (signalR.stateOf(s.stateEvent!).isEmpty) {
          client.getActionState(s.type).then((state) {
            if (state != null) signalR.seedState(s.stateEvent!, state);
          }).catchError((_) {});
        }
      }
    } catch (_) {
      // PC sem /api/actions/schema (anterior à 1.8): fica o catálogo embutido.
      if (generation == _generation) _loading = null;
    }
  }

  /// Nome de um tipo para mostrar, mesmo quando o catálogo não o tem agora (plugins
  /// desligados no PC).
  String titleOf(String type) =>
      find(type)?.title ??
      (type == pluginActionType ? tr('Plugin (experimental)') : type);

  ActionSchema? find(String? type) {
    if (type == null) return null;
    final t = type.toLowerCase();
    for (final s in schemas.value) {
      if (s.type.toLowerCase() == t) return s;
    }
    // Apelidos antigos gravados em perfis.
    if (t == 'launchapp') return find('launch_app');
    if (t == 'keyboard_key' || t == 'send_key') return find('key');
    return null;
  }
}
