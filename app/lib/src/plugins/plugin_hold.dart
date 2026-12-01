import 'dart:async';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/services/signalr_service.dart';
import 'package:flutter/material.dart';

/// De quanto em quanto tempo o app avisa o PC que o dedo continua na tecla. O PC solta
/// sozinho depois de 10 s sem aviso (app travado, rede que sumiu).
const pluginHoldKeepAlive = Duration(seconds: 3);

/// Um aperto de botão de plugin em andamento: aperta no PC, avisa que continua e solta.
class PluginHoldSender {
  Timer? _keep;
  String? _held;
  SignalRService? _service;

  bool get active => _held != null;

  /// Falso sem conexão com o PC: nada foi apertado.
  bool start(String buttonId) {
    stop();
    try {
      final service = Injector.get<SignalRService>();
      if (!service.holdPlugin(buttonId)) return false;
      _service = service;
      _held = buttonId;
      _keep = Timer.periodic(pluginHoldKeepAlive, (_) => service.keepPlugin(buttonId));
      return true;
    } catch (_) {
      return false;
    }
  }

  void stop() {
    _keep?.cancel();
    _keep = null;
    final id = _held;
    _held = null;
    if (id != null) _service?.releasePlugin(id);
  }
}

/// No configurador do PC: segurar para testar um botão de plugin salvo, como no celular.
class PluginHoldTestButton extends StatefulWidget {
  final String buttonId;

  const PluginHoldTestButton({super.key, required this.buttonId});

  @override
  State<PluginHoldTestButton> createState() => _PluginHoldTestButtonState();
}

class _PluginHoldTestButtonState extends State<PluginHoldTestButton> {
  final _hold = PluginHoldSender();
  late final AppLifecycleListener _lifecycle;
  int? _pointer;

  @override
  void initState() {
    super.initState();
    // A janela que perde o foco pode nunca avisar que o botão do mouse soltou.
    _lifecycle = AppLifecycleListener(onStateChange: (state) {
      if (state != AppLifecycleState.resumed) _lift(_pointer);
    });
  }

  @override
  void didUpdateWidget(PluginHoldTestButton old) {
    super.didUpdateWidget(old);
    if (old.buttonId != widget.buttonId) {
      _hold.stop();
      _pointer = null;
    }
  }

  @override
  void dispose() {
    _lifecycle.dispose();
    _hold.stop();
    super.dispose();
  }

  void _lift(int? pointer) {
    if (pointer == null || _pointer != pointer) return;
    _hold.stop();
    if (mounted) setState(() => _pointer = null);
  }

  @override
  Widget build(BuildContext context) {
    final down = _pointer != null;
    return Listener(
      behavior: HitTestBehavior.opaque,
      onPointerDown: (e) {
        if (_pointer != null || e.buttons & 1 == 0) return;
        if (_hold.start(widget.buttonId)) setState(() => _pointer = e.pointer);
      },
      onPointerUp: (e) => _lift(e.pointer),
      onPointerCancel: (e) => _lift(e.pointer),
      child: IgnorePointer(
        child: FilledButton.tonalIcon(
          // Os gestos são os do Listener; isto é só a aparência.
          onPressed: () {},
          icon: Icon(down ? Icons.radio_button_checked : Icons.touch_app),
          label: Text(down ? tr('Tecla apertada') : tr('Segure para testar')),
        ),
      ),
    );
  }
}
