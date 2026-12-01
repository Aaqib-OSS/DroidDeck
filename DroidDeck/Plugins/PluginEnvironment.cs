using System.Diagnostics;

namespace DroidDeck.Plugins
{
    /// <summary>O Node.js do PC. O DroidDeck nao baixa nem embute runtimes.</summary>
    public sealed record NodeInstall(string Path, string Version, int Major);

    public interface INodeLocator
    {
        /// <summary>Null se nao ha um node.exe que responda.</summary>
        NodeInstall? Locate();
    }

    public sealed class SystemNodeLocator : INodeLocator
    {
        private readonly object _lock = new();
        private (string path, DateTime written, NodeInstall? node)? _cache;

        public NodeInstall? Locate()
        {
            var path = SystemPluginLauncher.FindNode();
            if (path == null) return null;
            lock (_lock)
            {
                var written = File.GetLastWriteTimeUtc(path);
                if (_cache is { } c && c.path == path && c.written == written) return c.node;
                var node = Ask(path);
                // Uma falha passageira nao fica guardada.
                if (node != null) _cache = (path, written, node);
                return node;
            }
        }

        private static NodeInstall? Ask(string path)
        {
            try
            {
                var start = new ProcessStartInfo(path, "--version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                };
                start.Environment.Remove("NODE_OPTIONS");
                using var process = Process.Start(start);
                if (process == null) return null;
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(10_000))
                {
                    process.Kill();
                    return null;
                }
                return Parse(path, output.GetAwaiter().GetResult());
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        internal static NodeInstall? Parse(string path, string output)
        {
            var version = output.Trim().TrimStart('v');
            return Major(version) is { } major ? new NodeInstall(path, version, major) : null;
        }

        /// <summary>"20", "24.1.0" -> 20, 24.</summary>
        internal static int? Major(string? version) =>
            int.TryParse((version ?? "").Trim().TrimStart('v').Split('.')[0], out var major) && major > 0 ? major : null;
    }

    public interface IUrlOpener
    {
        void Open(Uri url);
    }

    public sealed class SystemUrlOpener : IUrlOpener
    {
        public void Open(Uri url)
        {
            using var _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
    }

    /// <summary>
    /// openUrl de plugin: so http e https, e com limite de frequencia, para um plugin com
    /// defeito (ou hostil) nao encher a tela do PC de abas.
    /// </summary>
    public sealed class UrlGate
    {
        private const int MaxLength = 2048;
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        private readonly object _lock = new();
        private readonly Queue<(DateTime at, string plugin)> _opened = new();
        private readonly IUrlOpener _opener;
        private readonly Func<DateTime> _now;

        public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(2);
        public int PerPluginPerMinute { get; init; } = 5;
        public int PerMinute { get; init; } = 10;

        public UrlGate(IUrlOpener opener, Func<DateTime>? now = null)
        {
            _opener = opener;
            _now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>Abre no PC, ou devolve por que nao abriu (texto para o log).</summary>
        public string? TryOpen(string pluginId, string url)
        {
            if (url.Length > MaxLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
                return "refused: only http and https addresses are opened";

            lock (_lock)
            {
                var now = _now();
                while (_opened.Count > 0 && now - _opened.Peek().at >= Window) _opened.Dequeue();
                var mine = _opened.Where(o => o.plugin == pluginId).ToList();
                if (_opened.Count >= PerMinute || mine.Count >= PerPluginPerMinute
                    || (mine.Count > 0 && now - mine[^1].at < MinInterval))
                    return "refused: too many addresses opened";
                _opened.Enqueue((now, pluginId));
            }

            try
            {
                _opener.Open(uri);
                return null;
            }
            catch (Exception ex)
            {
                return "could not open: " + ex.Message;
            }
        }
    }
}
