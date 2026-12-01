using System.Text.RegularExpressions;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// O script do DroidDeck que roda ANTES dos scripts da pagina do plugin, para telas feitas
    /// para o aplicativo do Stream Deck nao quebrarem no sandbox. E fixo (sem segredo nem dado
    /// do plugin) e nao da a pagina nada que ela ja nao pudesse fazer: o armazenamento e so
    /// memoria dela, o "ws://localhost" desta porta vira o 127.0.0.1 que ela ja alcanca, e os
    /// links saem pelo mesmo "openUrl" (com o mesmo filtro e limite) que ela ja pode mandar.
    /// </summary>
    internal static class PluginInspectorShim
    {
        // "(?>...)": cada espaco ou comentario antes do doctype e consumido de uma vez, entao um
        // arquivo hostil nao faz a expressao voltar atras sem fim.
        private static readonly Regex Doctype = new(
            @"\A﻿?(?>\s+|<!--.*?-->|<\?[^>]*>)*<!doctype[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        /// <summary>
        /// Poe <paramref name="tag"/> logo depois do doctype (antes dele a pagina cairia em modo
        /// quirks). Sem doctype ela ja esta nesse modo: vai no comeco.
        /// </summary>
        public static string InsertFirst(string html, string tag)
        {
            var end = 0;
            try
            {
                if (Doctype.Match(html) is { Success: true } match) end = match.Length;
            }
            catch (RegexMatchTimeoutException) { }
            return html.Insert(end, tag);
        }

        public const string Script = """
            (function () {
              "use strict";

              // Com origem opaca, so TOCAR em localStorage ou sessionStorage da erro e para o
              // script da pagina. No lugar entra um que vive so enquanto a tela esta aberta.
              function memoryStorage() {
                var data = new Map();
                var methods = {
                  getItem: function (key) { key = String(key); return data.has(key) ? data.get(key) : null; },
                  setItem: function (key, value) { data.set(String(key), String(value)); },
                  removeItem: function (key) { data.delete(String(key)); },
                  clear: function () { data.clear(); },
                  key: function (index) { var keys = Array.from(data.keys()); return index >= 0 && index < keys.length ? keys[index] : null; }
                };
                return new Proxy(methods, {
                  get: function (target, name) {
                    if (name === "length") return data.size;
                    return name in target ? target[name] : data.get(name);
                  },
                  set: function (target, name, value) { data.set(String(name), String(value)); return true; },
                  deleteProperty: function (target, name) { data.delete(name); return true; },
                  has: function (target, name) { return name === "length" || name in target || data.has(name); },
                  ownKeys: function () { return Array.from(data.keys()); },
                  getOwnPropertyDescriptor: function (target, name) {
                    return data.has(name)
                      ? { value: data.get(name), writable: true, enumerable: true, configurable: true }
                      : undefined;
                  }
                });
              }
              ["localStorage", "sessionStorage"].forEach(function (name) {
                try { void window[name]; return; } catch (e) { }
                Object.defineProperty(window, name, { configurable: true, enumerable: true, value: memoryStorage() });
              });
              try { void document.cookie; } catch (e) {
                Object.defineProperty(document, "cookie", { configurable: true, get: function () { return ""; }, set: function () { } });
              }

              // Ha paginas que abrem o WebSocket por "localhost". Aqui ele vira 127.0.0.1, so para a
              // porta desta tela. Liberar "localhost" na politica seria pior: o navegador pode tentar
              // [::1], onde o PC nao escuta, e outro programa na mesma porta receberia o segredo.
              function sameServer(value) {
                try {
                  var url = new URL(String(value));
                  if (url.protocol !== "ws:" || url.hostname !== "localhost" || url.port !== window.location.port
                    || url.username || url.password) return value;
                  url.hostname = "127.0.0.1";
                  return url.href;
                } catch (e) { return value; }
              }
              // Proxy: as constantes, o prototype, o instanceof e quem estende a classe continuam iguais.
              window.WebSocket = new Proxy(window.WebSocket, {
                construct: function (target, args, newTarget) {
                  if (args.length) args = [sameServer(args[0])].concat(args.slice(1));
                  return Reflect.construct(target, args, newTarget);
                }
              });

              // Janelas e links para a web: o sandbox os bloqueia. Viram o "openUrl" da propria
              // conexao da pagina (a que se registrou), que o PC filtra e limita.
              var send = WebSocket.prototype.send;
              var socket = null;
              WebSocket.prototype.send = function (data) {
                var result = send.apply(this, arguments);
                if (typeof data === "string" && data.indexOf("registerPropertyInspector") >= 0) socket = this;
                return result;
              };
              // So http e https, e nunca o servidor desta tela (o endereco tem o segredo dela).
              function webAddress(value) {
                if (value === undefined || value === null || value === "") return null;
                try {
                  var url = new URL(String(value), document.baseURI);
                  return (url.protocol === "http:" || url.protocol === "https:") && url.host !== window.location.host
                    ? url.href : null;
                } catch (e) { return null; }
              }
              function openOnPc(url) {
                if (socket && socket.readyState === 1)
                  send.call(socket, JSON.stringify({ event: "openUrl", payload: { url: url } }));
              }
              // Como num navegador que bloqueou a janela, devolve null: nao ha janela para a pagina.
              window.open = function (value) {
                var url = webAddress(value);
                if (url) openOnPc(url);
                return null;
              };
              // Na subida do evento: um preventDefault da pagina no elemento ou no documento vale.
              window.addEventListener("click", function (event) {
                if (event.defaultPrevented) return;
                var link = event.composedPath().find(function (node) {
                  return node instanceof Element && (node.localName === "a" || node.localName === "area")
                    && node.hasAttribute("href");
                });
                var url = link && webAddress(link.getAttribute("href"));
                if (!url) return;
                event.preventDefault();
                openOnPc(url);
              });
            })();
            """;
    }
}
