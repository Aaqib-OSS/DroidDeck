using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using DroidDeck.Models;

namespace DroidDeck.Services
{
    /// <summary>
    /// Quem pode criar e disparar acoes que executam codigo no PC.
    ///
    /// Abrir programa, atalho de teclado e ativar janela dao execucao de codigo a quem os
    /// controla -- um atalho basta: Ctrl+Esc, digita "powershell", Enter. Antes, qualquer
    /// cliente com a chave mandava uma DeckAction arbitraria para /execute, ou gravava um
    /// perfil com um botao desses e depois o apertava. A chave trafega em HTTP pela LAN,
    /// entao vaza-la equivalia a entregar o PC.
    ///
    /// Requisicao HTTP e mensagem de rede (OSC, TCP, UDP) entram na mesma regra: saem do PC com
    /// o acesso de rede dele, inclusive a servicos que so aceitam localhost. Acao de plugin roda
    /// codigo de terceiros no PC.
    ///
    /// Regra: acao privilegiada so nasce ou muda pelo proprio PC (configurador em
    /// localhost). Clientes remotos (o celular) continuam apertando esses botoes -- pelo id,
    /// e o servidor le a acao do perfil salvo -- e editando os demais tipos livremente.
    /// </summary>
    public static class ActionPolicy
    {
        private static readonly HashSet<string> PrivilegedTypes =
            new(StringComparer.OrdinalIgnoreCase) { "launchapp", "launch_app", "activatewindow", "hotkey", "key", "keyboard_key", "send_key", "http", "script", "network", "plugin" };

        private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

        /// <summary>Requisicao vinda da propria maquina (loopback).</summary>
        public static bool IsLocal(IPAddress? ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return IPAddress.IsLoopback(ip);
        }

        /// <summary>
        /// Requisicao do proprio PC: loopback que nao veio de um celular pelo cabo USB (o
        /// adb reverse tambem chega como loopback; ver Lib/UsbBridge.cs).
        /// </summary>
        public static bool IsLocal(Microsoft.AspNetCore.Http.ConnectionInfo connection) =>
            IsLocal(connection.RemoteIpAddress) &&
            !Lib.UsbBridge.IsForwarded(connection.RemoteIpAddress, connection.RemotePort);

        /// <summary>
        /// O cabecalho Host e um endereco de loopback do proprio PC? Um site que aponta o
        /// proprio nome para 127.0.0.1 (DNS rebinding) chega por loopback e como
        /// same-origin, mas o Host continua sendo o nome dele.
        /// </summary>
        public static bool IsLoopbackHost(Microsoft.AspNetCore.Http.HostString host) =>
            string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Host == "127.0.0.1" || host.Host == "[::1]";

        /// <summary>A acao executa codigo no PC? Multi-acao herda dos passos.</summary>
        public static bool IsPrivileged(DeckAction? action)
        {
            if (action == null) return false;
            if (PrivilegedTypes.Contains(action.Type ?? "")) return true;
            if (!string.Equals(action.Type, "multi", StringComparison.OrdinalIgnoreCase)) return false;

            if (!action.Parameters.TryGetValue("steps", out var stepsJson) || string.IsNullOrWhiteSpace(stepsJson))
                return false;
            try
            {
                var steps = JsonSerializer.Deserialize<List<MultiStep>>(stepsJson, JsonOpts);
                return steps != null && steps.Any(s => PrivilegedTypes.Contains(s?.Type ?? ""));
            }
            catch (JsonException)
            {
                // Nao da para saber o que tem dentro: na duvida, trata como privilegiada.
                return true;
            }
        }

        /// <summary>Mesmo tipo e mesmos parametros.</summary>
        public static bool SameAction(DeckAction? a, DeckAction? b)
        {
            if (a == null || b == null) return a == null && b == null;
            if (!string.Equals(a.Type, b.Type, StringComparison.OrdinalIgnoreCase)) return false;
            if (a.Parameters.Count != b.Parameters.Count) return false;
            foreach (var (key, value) in a.Parameters)
            {
                if (!b.Parameters.TryGetValue(key, out var other) || !string.Equals(value, other, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        /// <summary>Tipos de botao de informacao que executam algo no PC.</summary>
        private static readonly HashSet<string> PrivilegedInfoTypes =
            new(StringComparer.OrdinalIgnoreCase) { "command", "url" };

        public static bool IsPrivilegedInfo(DeckButton button) =>
            PrivilegedInfoTypes.Contains(button.DynamicType ?? "");

        private static bool SameInfo(DeckButton a, DeckButton b) =>
            string.Equals(a.DynamicType, b.DynamicType, StringComparison.OrdinalIgnoreCase) &&
            SameAction(new DeckAction { Parameters = a.DynamicParameters ?? new() },
                       new DeckAction { Parameters = b.DynamicParameters ?? new() });

        /// <summary>
        /// Uma acao que executa codigo, para mostrar a quem decide. Gesture e o slot do botao
        /// ou "info" (botao de informacao); Detail sao os parametros, que dizem o que roda --
        /// o rotulo do botao e escolhido por quem montou o perfil.
        /// </summary>
        public record PrivilegedItem(string Label, int Row, int Column, string Gesture, string Type, string Detail);

        private const int MaxDetail = 2000;

        public static List<PrivilegedItem> DescribePrivileged(DeckProfile profile)
        {
            var items = new List<PrivilegedItem>();
            foreach (var b in profile.Buttons)
            {
                void Add(string gesture, string? type, Dictionary<string, string>? parameters) =>
                    items.Add(new PrivilegedItem(b.Label ?? "", b.Row, b.Column, gesture,
                        (type ?? "").ToLowerInvariant(), Detail(parameters)));

                foreach (var slot in DeckButton.ActionSlots)
                {
                    var action = b.ActionFor(slot);
                    if (!IsPrivileged(action)) continue;
                    if (!string.Equals(action!.Type, "multi", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(slot, action.Type, action.Parameters);
                        continue;
                    }
                    // Multi-acao: mostra os passos que executam algo.
                    try
                    {
                        var steps = JsonSerializer.Deserialize<List<MultiStep>>(action.Parameters["steps"], JsonOpts)!;
                        foreach (var step in steps.Where(s => PrivilegedTypes.Contains(s?.Type ?? "")))
                            Add(slot, step!.Type, step.Parameters);
                    }
                    catch (Exception ex) when (ex is JsonException or NullReferenceException)
                    {
                        Add(slot, action.Type, action.Parameters);
                    }
                }
                if (IsPrivilegedInfo(b)) Add("info", b.DynamicType, b.DynamicParameters);
            }
            return items;
        }

        private static string Detail(Dictionary<string, string>? parameters)
        {
            if (parameters == null) return "";
            // Espacos e quebras de linha viram um so: um monte deles nao esconde o resto.
            var text = string.Join("; ", parameters.Select(kv => kv.Key + "=" +
                string.Join(" ", (kv.Value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
            return text.Length <= MaxDetail ? text : text[..MaxDetail] + $"… (+{text.Length - MaxDetail})";
        }

        /// <summary>Tira tudo que executa codigo. Devolve quantas acoes sairam.</summary>
        public static int StripPrivileged(DeckProfile profile)
        {
            var stripped = 0;
            foreach (var b in profile.Buttons)
            {
                foreach (var slot in DeckButton.ActionSlots)
                {
                    if (!IsPrivileged(b.ActionFor(slot))) continue;
                    switch (slot)
                    {
                        case "longPress": b.LongPressAction = null; break;
                        case "doubleTap": b.DoubleTapAction = null; break;
                        case "active": b.ActiveAction = null; break;
                        default: b.Action = null; break;
                    }
                    stripped++;
                }
                if (IsPrivilegedInfo(b))
                {
                    b.DynamicType = null;
                    b.DynamicParameters = null;
                    stripped++;
                }
            }
            return stripped;
        }

        /// <summary>
        /// Para gravacoes vindas de fora do PC: devolve o primeiro botao que cria ou altera
        /// uma acao privilegiada (comparando com o mesmo botao, pelo id, no perfil salvo),
        /// ou null se a gravacao so mexe no que e permitido. Mover, renomear, recolorir ou
        /// apagar um botao privilegiado continua liberado.
        /// </summary>
        public static DeckButton? FindRemoteViolation(DeckProfile incoming, DeckProfile? saved)
        {
            foreach (var button in incoming.Buttons ?? new List<DeckButton>())
            {
                var before = saved?.Buttons?.FirstOrDefault(b => b.Id == button.Id);
                // Toque, toque longo, toque duplo e a acao do estado ligado.
                foreach (var slot in DeckButton.ActionSlots)
                {
                    var action = button.ActionFor(slot);
                    if (!IsPrivileged(action)) continue;
                    if (before == null || !SameAction(before.ActionFor(slot), action))
                        return button;
                }
                // Botoes de informacao que rodam um comando ou leem uma URL no PC.
                if (IsPrivilegedInfo(button) &&
                    (before == null || !SameInfo(before, button)))
                    return button;
            }
            return null;
        }
    }
}
