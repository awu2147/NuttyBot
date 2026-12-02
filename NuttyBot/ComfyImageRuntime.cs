using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace NuttyBot;

internal interface IComfyImageRuntime : IAsyncDisposable
{
    Task StartAsync(CancellationToken ct);
    void ThrowIfExited();
    void DeleteTemporaryImage(string filename, string subfolder) { }
}

internal sealed class ComfyImageRuntime(ImageGenerationSettings settings) : IComfyImageRuntime
{
    private Process? _process;
    private SafeFileHandle? _job;
    private string? _temporaryDirectory;
    private readonly Queue<string> _log = new();

    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This image launcher requires Windows.");
        settings.Validate();
        // Refuse an occupied port instead of using or interrupting a server
        // someone started themselves. This process has its own lifetime.
        var probe = new TcpListener(IPAddress.Loopback, settings.Port);
        try { probe.Start(); }
        catch (SocketException ex) { throw new IOException("The dedicated image port is unavailable.", ex); }
        finally { probe.Stop(); }

        _temporaryDirectory = Path.Combine(Path.GetTempPath(), "NuttyBotImages", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temporaryDirectory);
        foreach (string directory in new[] { "temp", "output" })
            Directory.CreateDirectory(Path.Combine(_temporaryDirectory, directory));
        var start = new ProcessStartInfo(settings.PythonExecutable)
        {
            WorkingDirectory = settings.ComfyDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            "-s", "main.py", "--listen", "127.0.0.1", "--port", settings.Port.ToString(),
            "--disable-auto-launch", "--lowvram", "--cpu-vae", "--reserve-vram", "2",
            "--disable-all-custom-nodes", "--offline",
            "--temp-directory", Path.Combine(_temporaryDirectory, "temp"),
            "--output-directory", Path.Combine(_temporaryDirectory, "output")
        }) start.ArgumentList.Add(argument);

        _job = WindowsImageJob.Create();
        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, args) => Remember(args.Data);
        _process.ErrorDataReceived += (_, args) => Remember(args.Data);
        if (!_process.Start()) throw new IOException("Could not start the image runtime.");
        // Closing the job also kills the runtime if the bot is force-closed.
        // Assignment failure aborts this request; it must never leave an
        // unowned model process running in the background.
        WindowsImageJob.Assign(_job, _process);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        return Task.CompletedTask;
    }

    public void ThrowIfExited()
    {
        if (_process is not null && _process.HasExited)
        {
            string tail;
            lock (_log) tail = string.Join(Environment.NewLine, _log);
            throw new IOException($"Image runtime exited ({_process.ExitCode}). {tail}");
        }
    }

    private void Remember(string? line)
    {
        if (line is null) return;
        lock (_log)
        {
            _log.Enqueue(line.Length > 500 ? line[..500] : line);
            while (_log.Count > 15) _log.Dequeue();
        }
    }

    public void DeleteTemporaryImage(string filename, string subfolder)
    {
        if (_temporaryDirectory is null) return;
        string root = Path.GetFullPath(Path.Combine(_temporaryDirectory, "temp"));
        string folder = Path.GetFullPath(Path.Combine(root, subfolder));
        string target = Path.GetFullPath(Path.Combine(folder, filename));
        if (filename != Path.GetFileName(filename) ||
            !target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected temporary image path.");
        // Refuse links in the owned directory before deleting a single output.
        if (!HasReparsePoint(_temporaryDirectory) && TreeHasNoReparsePoints(root))
            File.Delete(target);
    }

    public async ValueTask DisposeAsync()
    {
        bool exited = true;
        try
        {
            _job?.Dispose();
            if (_process is { } process)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (InvalidOperationException) { } // Start failed.
                catch (OperationCanceledException) { exited = false; }
                process.Dispose();
            }
        }
        finally
        {
            // Keep a bounded diagnostic tail in the bot console, including
            // execution errors from a runtime that was still alive at timeout.
            string diagnosticTail;
            lock (_log) diagnosticTail = string.Join(Environment.NewLine, _log);
            if (diagnosticTail.Length > 0)
                Console.WriteLine($"ComfyUI request log:{Environment.NewLine}{diagnosticTail}");
            // Only delete our generated GUID directory beneath the fixed temp
            // root. Never follow junctions or delete ComfyUI/model directories.
            if (exited && _temporaryDirectory is { } folder)
            {
                string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NuttyBotImages"));
                string target = Path.GetFullPath(folder);
                try
                {
                    if (string.Equals(Path.GetDirectoryName(target), root, StringComparison.OrdinalIgnoreCase) &&
                        Guid.TryParseExact(Path.GetFileName(target), "N", out _) && Directory.Exists(target) &&
                        !HasReparsePoint(root) && TreeHasNoReparsePoints(target))
                        Directory.Delete(target, recursive: true);
                }
                catch (IOException ex) { Console.WriteLine($"Could not clean image temp files: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { Console.WriteLine($"Could not clean image temp files: {ex.Message}"); }
            }
        }
    }

    private static bool HasReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool TreeHasNoReparsePoints(string folder)
    {
        var remaining = new Stack<string>();
        remaining.Push(folder);
        while (remaining.TryPop(out string? current))
        {
            if (HasReparsePoint(current)) return false;
            foreach (string entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                if ((attributes & FileAttributes.Directory) != 0) remaining.Push(entry);
            }
        }
        return true;
    }
}

internal static class WindowsImageJob
{
    public static SafeFileHandle Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var limits = new ExtendedLimits { BasicLimitInformation = new BasicLimits { LimitFlags = 0x2000 } };
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
        {
            int error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new System.ComponentModel.Win32Exception(error);
        }
        return job;
    }

    public static void Assign(SafeFileHandle job, Process process)
    {
        if (!AssignProcessToJobObject(job, process.Handle))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not bind image runtime to bot lifetime.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong A, B, C, D, E, F; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
