using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DroidDeck.Lib;
using Microsoft.Extensions.Logging;

namespace DroidDeck.Plugins
{
    /// <summary>
    /// O que o PC guarda de um plugin: as configuracoes globais e as de cada instancia (cada
    /// botao + gesto). Podem ter tokens de contas, entao ficam num <see cref="SecretFile"/>
    /// (DPAPI), fora dos perfis: nao vao para o celular, para o backup nem para o link de
    /// compartilhamento.
    ///
    /// Uma instancia cujo botao sumiu continua guardada por um tempo (desfazer, restaurar um
    /// backup, mover o botao por outro caminho) e depois e apagada.
    /// </summary>
    internal sealed class PluginDataStore : IDisposable
    {
        private const int MaxInstances = 2000;
        private const int MaxOrphans = 300;

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public sealed class Instance
        {
            public string ButtonId { get; set; } = "";
            public string Slot { get; set; } = "";
            public string Action { get; set; } = "";
            public int State { get; set; }
            public JsonObject Settings { get; set; } = new();
            /// <summary>Ver <see cref="PluginResources"/>: so textos.</summary>
            public JsonObject Resources { get; set; } = new();
            public DateTime? OrphanedAt { get; set; }

            public Instance Copy() => new()
            {
                ButtonId = ButtonId, Slot = Slot, Action = Action, State = State,
                Settings = (JsonObject)Settings.DeepClone(), Resources = (JsonObject)Resources.DeepClone(),
                OrphanedAt = OrphanedAt,
            };
        }

        /// <summary>
        /// Um perfil do manifest que o usuario instalou: os ids dos perfis que o DroidDeck
        /// criou. E a UNICA lista do que o switchToProfile do plugin alcanca.
        /// </summary>
        public sealed class Bundled
        {
            public List<string> Pages { get; set; } = new();
            public List<string> All { get; set; } = new();
        }

        private sealed class Data
        {
            public Dictionary<string, Bundled> Profiles { get; set; } = new();
            public JsonObject Global { get; set; } = new();
            public Dictionary<string, Instance> Instances { get; set; } = new();
        }

        private readonly string _path;
        private readonly ILogger _logger;
        private readonly TimeSpan _saveDelay;
        private readonly object _lock = new();
        private readonly object _writeLock = new();
        private readonly System.Threading.Timer _timer;
        private readonly Data _data;
        private bool _dirty;
        private bool _scheduled;
        private bool _deleted;

        public PluginDataStore(string path, ILogger logger, TimeSpan saveDelay)
        {
            _path = path;
            _logger = logger;
            _saveDelay = saveDelay;
            _data = Load();
            _timer = new System.Threading.Timer(_ => Flush());
        }

        /// <summary>
        /// O contexto de uma instancia: o mesmo botao, gesto e acao dao sempre o mesmo, em
        /// qualquer execucao. Uma copia do botao tem outro id, logo outro contexto.
        /// </summary>
        public static string Context(string buttonId, string slot, string pluginId, string actionId) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join('\n', buttonId, slot, pluginId.ToLowerInvariant(), actionId))), 0, 16);

        private Data Load()
        {
            if (!File.Exists(_path)) return new Data();
            try
            {
                var data = JsonSerializer.Deserialize<Data>(SecretFile.ReadAllText(_path), Json) ?? new Data();
                data.Global ??= new JsonObject();
                data.Profiles ??= new Dictionary<string, Bundled>();
                data.Instances ??= new Dictionary<string, Instance>();
                foreach (var instance in data.Instances.Values)
                {
                    instance.Settings ??= new JsonObject();
                    instance.Resources ??= new JsonObject();
                }
                return data;
            }
            catch (Exception ex)
            {
                // Guardado de lado em vez de sobrescrito: pode ser um arquivo de outra conta ou PC.
                _logger.LogWarning(ex, "Plugin data {File} is unreadable; starting empty", Path.GetFileName(_path));
                try { File.Move(_path, _path + ".bad", overwrite: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return new Data();
            }
        }

        public JsonObject Global
        {
            get { lock (_lock) return (JsonObject)_data.Global.DeepClone(); }
        }

        public void SetGlobal(JsonObject value)
        {
            lock (_lock)
            {
                _data.Global = (JsonObject)value.DeepClone();
                Changed();
            }
        }

        public Bundled? GetBundled(string name)
        {
            lock (_lock)
                return _data.Profiles.TryGetValue(name, out var found)
                    ? new Bundled { Pages = found.Pages.ToList(), All = found.All.ToList() }
                    : null;
        }

        public void SetBundled(string name, Bundled profiles)
        {
            lock (_lock)
            {
                _data.Profiles[name] = profiles;
                Changed();
            }
        }

        public Instance? Get(string context)
        {
            lock (_lock) return _data.Instances.TryGetValue(context, out var i) ? i.Copy() : null;
        }

        /// <summary>A instancia desse contexto, criada vazia se nao existir.</summary>
        public Instance Ensure(string context, string buttonId, string slot, string actionId)
        {
            lock (_lock)
            {
                if (!_data.Instances.TryGetValue(context, out var instance))
                {
                    instance = new Instance { ButtonId = buttonId, Slot = slot, Action = actionId };
                    if (_data.Instances.Count < MaxInstances) _data.Instances[context] = instance;
                    Changed();
                }
                else if (instance.OrphanedAt != null)
                {
                    instance.OrphanedAt = null;
                    Changed();
                }
                return instance.Copy();
            }
        }

        public void SetSettings(string context, JsonObject settings)
        {
            lock (_lock)
            {
                if (!_data.Instances.TryGetValue(context, out var instance)
                    || JsonNode.DeepEquals(instance.Settings, settings)) return;
                instance.Settings = (JsonObject)settings.DeepClone();
                Changed();
            }
        }

        public void SetResources(string context, JsonObject resources)
        {
            lock (_lock)
            {
                if (!_data.Instances.TryGetValue(context, out var instance)
                    || JsonNode.DeepEquals(instance.Resources, resources)) return;
                instance.Resources = (JsonObject)resources.DeepClone();
                Changed();
            }
        }

        public void SetState(string context, int state)
        {
            lock (_lock)
            {
                if (!_data.Instances.TryGetValue(context, out var instance) || instance.State == state) return;
                instance.State = state;
                Changed();
            }
        }

        /// <summary>O botao foi copiado: a copia ganha as configuracoes numa instancia propria.</summary>
        public void CopyButton(string pluginId, string sourceButtonId, string newButtonId)
        {
            lock (_lock)
            {
                var originals = _data.Instances.Values.Where(i => i.ButtonId == sourceButtonId && i.OrphanedAt == null).ToList();
                foreach (var original in originals)
                {
                    if (_data.Instances.Count >= MaxInstances) break;
                    var copy = original.Copy();
                    copy.ButtonId = newButtonId;
                    _data.Instances[Context(newButtonId, copy.Slot, pluginId, copy.Action)] = copy;
                    Changed();
                }
            }
        }

        /// <summary>Marca como orfas as instancias fora de <paramref name="live"/> e apaga as vencidas.</summary>
        public void Retain(IReadOnlySet<string> live, DateTime now, TimeSpan keep)
        {
            lock (_lock)
            {
                var changed = false;
                foreach (var (context, instance) in _data.Instances)
                {
                    DateTime? orphaned = live.Contains(context) ? null : instance.OrphanedAt ?? now;
                    if (orphaned == instance.OrphanedAt) continue;
                    instance.OrphanedAt = orphaned;
                    changed = true;
                }
                var orphans = _data.Instances.Where(i => i.Value.OrphanedAt != null)
                    .OrderByDescending(i => i.Value.OrphanedAt).ToList();
                var expired = orphans.Where((o, index) => index >= MaxOrphans || now - o.Value.OrphanedAt!.Value > keep).ToList();
                foreach (var old in expired) _data.Instances.Remove(old.Key);
                if (changed || expired.Count > 0) Changed();
            }
        }

        // Sempre dentro de _lock. Um plugin que grava sem parar vira uma escrita por intervalo.
        private void Changed()
        {
            _dirty = true;
            if (_scheduled || _deleted) return;
            _scheduled = true;
            _timer.Change(_saveDelay, Timeout.InfiniteTimeSpan);
        }

        public void Flush()
        {
            lock (_writeLock)
            {
                string json;
                lock (_lock)
                {
                    _scheduled = false;
                    if (!_dirty || _deleted) return;
                    _dirty = false;
                    json = JsonSerializer.Serialize(_data, Json);
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                    SecretFile.WriteAllText(_path, json);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not save plugin data {File}", Path.GetFileName(_path));
                    lock (_lock) Changed();
                }
            }
        }

        /// <summary>Desinstalacao: apaga o arquivo e nunca mais grava.</summary>
        public void Delete()
        {
            lock (_writeLock)
            {
                lock (_lock) _deleted = true;
                _timer.Dispose();
                foreach (var file in new[] { _path, _path + ".tmp", _path + ".bad" })
                {
                    try { File.Delete(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex, "Could not delete plugin data {File}", Path.GetFileName(file));
                    }
                }
            }
        }

        public void Dispose()
        {
            Flush();
            _timer.Dispose();
        }
    }
}
