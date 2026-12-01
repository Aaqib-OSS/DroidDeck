using Microsoft.Win32;

namespace DroidDeck.Plugins
{
    /// <summary>Avisos do Windows que viram eventos de plugin. Os testes usam um falso.</summary>
    public interface IPowerEvents
    {
        /// <summary>O PC voltou da suspensao ou da hibernacao.</summary>
        event Action? Resumed;
    }

    /// <summary>So assina o aviso do Windows enquanto alguem esta ouvindo.</summary>
    public sealed class SystemPowerEvents : IPowerEvents
    {
        private readonly object _lock = new();
        private Action? _resumed;

        public event Action? Resumed
        {
            add
            {
                lock (_lock)
                {
                    if (_resumed == null) SystemEvents.PowerModeChanged += OnPowerModeChanged;
                    _resumed += value;
                }
            }
            remove
            {
                lock (_lock)
                {
                    if (_resumed == null) return;
                    _resumed -= value;
                    if (_resumed == null) SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                }
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) _resumed?.Invoke();
        }
    }

    /// <summary>
    /// ApplicationsToMonitor: a lista de processos do PC, lida no maximo uma vez por intervalo
    /// e so quando a fila de um plugin que declarou aplicativos pergunta. A lista nunca vai
    /// para um plugin: dela so sai quais dos nomes que ELE declarou estao abertos.
    /// </summary>
    internal sealed class ProcessSnapshot
    {
        private readonly Func<IReadOnlySet<string>> _read;
        private readonly TimeSpan _interval;
        private readonly object _lock = new();
        private IReadOnlySet<string>? _last;
        private long _readAt;

        public ProcessSnapshot(Func<IReadOnlySet<string>> read, TimeSpan interval)
        {
            _read = read;
            _interval = interval;
        }

        /// <summary>Os processos abertos (sem .exe, em minusculas), com ate um intervalo de atraso.</summary>
        public IReadOnlySet<string> Running()
        {
            lock (_lock)
            {
                var now = Environment.TickCount64;
                if (_last == null || now - _readAt >= _interval.TotalMilliseconds)
                {
                    _last = _read();
                    _readAt = now;
                }
                return _last;
            }
        }

        /// <summary>"Elgato Wave Link.exe" -> "elgato wave link", como o Windows nomeia o processo.</summary>
        public static string Normalize(string application)
        {
            var name = application.Trim().ToLowerInvariant();
            return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
        }
    }
}
