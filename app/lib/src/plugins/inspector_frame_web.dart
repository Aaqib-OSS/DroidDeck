import 'dart:js_interop';

import 'package:flutter/widgets.dart';
import 'package:web/web.dart' as web;

/// A página é código de terceiros. Sem allow-same-origin (a origem dela fica opaca: não
/// alcança o configurador, o armazenamento nem a chave), sem popups e sem navegar a janela
/// de cima. O configurador não ouve postMessage dela: a conversa é só pelo WebSocket com o
/// PC.
const _sandbox = 'allow-scripts allow-forms';

/// [onLeftPage]: o iframe carregou uma segunda vez, ou seja, a tela saiu da página do
/// plugin (um link, um redirecionamento).
Widget buildInspectorFrame(String url, {required VoidCallback onLeftPage}) =>
    HtmlElementView.fromTagName(
      key: ValueKey(url),
      tagName: 'iframe',
      onElementCreated: (element) {
        final frame = element as web.HTMLIFrameElement;
        var loads = 0;
        frame.addEventListener(
            'load',
            ((web.Event _) {
              if (++loads > 1) onLeftPage();
            }).toJS);
        // Os atributos de proteção vêm antes do endereço.
        frame.setAttribute('sandbox', _sandbox);
        frame.setAttribute('referrerpolicy', 'no-referrer');
        frame.style.border = '0';
        // As telas são feitas para o fundo escuro do aplicativo do Stream Deck; muitas usam
        // texto claro e não pintam o fundo, e sumiriam no tema claro.
        frame.style.backgroundColor = '#2d2d2d';
        frame.style.width = '100%';
        frame.style.height = '100%';
        frame.src = url;
      },
    );
