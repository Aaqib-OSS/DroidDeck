import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:signals_flutter/signals_flutter.dart';

import 'plugin_models.dart';

/// O visual ao vivo das teclas de plugin. Um signal por botão: um plugin que anima uma
/// tecla várias vezes por segundo só redesenha aquela tecla, não a grade.
class PluginLookStore {
  /// Os plugins estão ligados no PC? Null = o PC ainda não disse (ou sem conexão).
  final enabled = signal<bool?>(null);

  /// O PC aceita segurar teclas de plugin? Um PC antigo não diz, e o toque vai pelo /press.
  final holdSupported = signal(false);

  /// O PC tem dials? Null = ainda não disse (o botão é desenhado como dial); false = um PC
  /// antigo, em que o botão volta a ser uma tecla comum.
  final dialsSupported = signal<bool?>(null);

  final Map<String, Signal<Map<String, PluginLook>>> _buttons = {};
  final _feedback = StreamController<PluginFeedback>.broadcast(sync: true);

  /// Visual de um botão, por gesto ('tap', 'longPress', 'doubleTap', 'active').
  Signal<Map<String, PluginLook>> of(String buttonId) =>
      _buttons.putIfAbsent(buttonId, () => signal<Map<String, PluginLook>>(const {}));

  /// showOk / showAlert. Não é estado: quem não está na tela perde o aviso.
  Stream<PluginFeedback> get feedback => _feedback.stream;

  /// ReceivePluginState (ao conectar e ao ligar ou desligar o recurso): troca tudo.
  void applyState(Object? payload) {
    if (payload is! Map) return;
    final buttons = payload['buttons'];
    final next = <String, Map<String, PluginLook>>{};
    if (buttons is Map) {
      for (final MapEntry(:key, :value) in buttons.entries) {
        if (value is! Map) continue;
        next['$key'] = {
          for (final slot in value.entries)
            if (PluginLook.fromJson(slot.value) case final look?) '${slot.key}': look,
        };
      }
    }
    batch(() {
      enabled.value = payload['enabled'] == true;
      holdSupported.value = payload['hold'] == true;
      dialsSupported.value = payload['dials'] == true;
      for (final MapEntry(:key, :value) in _buttons.entries) {
        if (!next.containsKey(key)) _set(value, const {});
      }
      for (final MapEntry(:key, :value) in next.entries) {
        _set(of(key), value);
      }
    });
  }

  /// ReceivePluginLook: uma tecla mudou. `look: null` tira.
  void applyLook(Object? payload) {
    if (payload is! Map) return;
    final id = payload['buttonId'], slot = payload['slot'];
    if (id is! String || slot is! String) return;
    final target = of(id);
    final next = Map<String, PluginLook>.of(target.peek());
    final look = PluginLook.fromJson(payload['look']);
    if (look == null) {
      next.remove(slot);
    } else {
      next[slot] = look;
    }
    _set(target, next);
  }

  /// ReceivePluginFeedback.
  void applyFeedback(Object? payload) {
    final feedback = PluginFeedback.fromJson(payload);
    if (feedback != null) _feedback.add(feedback);
  }

  /// Conexão caiu ou o PC mudou: nada do que estava na tela vale mais.
  void clear() {
    batch(() {
      enabled.value = null;
      holdSupported.value = false;
      dialsSupported.value = null;
      for (final s in _buttons.values) {
        _set(s, const {});
      }
    });
  }

  void _set(Signal<Map<String, PluginLook>> target, Map<String, PluginLook> value) {
    if (!mapEquals(target.peek(), value)) target.value = value;
  }
}
