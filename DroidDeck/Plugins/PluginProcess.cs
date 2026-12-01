using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DroidDeck.Plugins
{
    public sealed record PluginLaunchRequest(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory);

    /// <summary>Um plugin em execucao. Dispose encerra a arvore de processos.</summary>
    public interface IPluginProcess : IDisposable
    {
        /// <summary>Completa com o codigo de saida quando o processo principal termina.</summary>
        Task<int> Exited { get; }
    }

    public interface IPluginLauncher
    {
        /// <param name="output">Recebe stdout/stderr em pedacos de tamanho limitado.</param>
        IPluginProcess Launch(PluginLaunchRequest request, Action<string> output);
    }

    public sealed class SystemPluginLauncher : IPluginLauncher
    {
        public IPluginProcess Launch(PluginLaunchRequest request, Action<string> output)
        {
            var start = new ProcessStartInfo(request.FileName)
            {
                WorkingDirectory = request.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            // ArgumentList faz o escape de cada argumento (o -info e um JSON cheio de aspas).
            foreach (var argument in request.Arguments) start.ArgumentList.Add(argument);
            // Opcoes do Node herdadas do usuario (ex.: --require) nao valem para o plugin.
            start.Environment.Remove("NODE_OPTIONS");

            return new SystemPluginProcess(start, output);
        }

        /// <summary>
        /// Procura o node.exe so nas pastas absolutas do PATH: passar "node" ao Process.Start
        /// procuraria antes na pasta do app e na pasta atual.
        /// </summary>
        internal static string? FindNode() =>
            (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(Path.IsPathFullyQualified)
                .Select(dir => Path.Combine(dir, "node.exe"))
                .FirstOrDefault(File.Exists);

        private sealed class SystemPluginProcess : IPluginProcess
        {
            private readonly Process _process;
            private readonly KillOnCloseJob _job = new();
            private int _disposed;

            public Task<int> Exited { get; }

            public SystemPluginProcess(ProcessStartInfo start, Action<string> output)
            {
                try
                {
                    _process = Process.Start(start) ?? throw new InvalidOperationException("the plugin process did not start");
                }
                catch
                {
                    _job.Dispose();
                    throw;
                }

                try
                {
                    // Ha uma janela minima entre o Start e a atribuicao em que um filho criado
                    // pelo plugin escaparia do job.
                    _job.Assign(_process);
                }
                catch (Win32Exception) when (_process.HasExited)
                {
                    // Terminou antes de entrar no job; quem espera ve isso pelo Exited.
                }
                catch
                {
                    Dispose();
                    throw;
                }

                Exited = WaitAsync(_process);
                _ = DrainAsync(_process.StandardOutput, output);
                _ = DrainAsync(_process.StandardError, output);
            }

            private static async Task<int> WaitAsync(Process process)
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
                return process.ExitCode;
            }

            // Le em blocos: com leitura por linha, um plugin que nunca quebra a linha faria a
            // memoria crescer sem limite. Sem leitura nenhuma, o pipe cheio travaria o plugin.
            private static async Task DrainAsync(StreamReader reader, Action<string> output)
            {
                var buffer = new char[2048];
                try
                {
                    int read;
                    while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                        output(new string(buffer, 0, read));
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

                // Fechar o job mata todos os descendentes, mesmo que o pai ja tenha saido.
                _job.Dispose();
                try
                {
                    if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(5000);
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
                // O Process nao e descartado aqui: WaitAsync ainda le o ExitCode dele.
            }
        }

        /// <summary>
        /// Job object do Windows com KILL_ON_JOB_CLOSE: se o host fechar (ou cair), o sistema
        /// encerra o plugin e os filhos dele.
        /// </summary>
        private sealed class KillOnCloseJob : IDisposable
        {
            private const int ExtendedLimitInformation = 9;
            private const uint KillOnJobClose = 0x2000;
            private readonly SafeFileHandle _handle;

            public KillOnCloseJob()
            {
                _handle = CreateJobObject(IntPtr.Zero, null);
                if (_handle.IsInvalid) throw new Win32Exception();

                var info = new JobObjectExtendedLimitInformation();
                info.BasicLimitInformation.LimitFlags = KillOnJobClose;
                if (!SetInformationJobObject(_handle, ExtendedLimitInformation, ref info,
                        (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
                    throw new Win32Exception();
            }

            public void Assign(Process process)
            {
                if (!AssignProcessToJobObject(_handle, process.SafeHandle)) throw new Win32Exception();
            }

            public void Dispose() => _handle.Dispose();

            [StructLayout(LayoutKind.Sequential)]
            private struct JobObjectBasicLimitInformation
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IoCounters
            {
                public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
                public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JobObjectExtendedLimitInformation
            {
                public JobObjectBasicLimitInformation BasicLimitInformation;
                public IoCounters IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass,
                ref JobObjectExtendedLimitInformation info, uint length);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
        }
    }
}
