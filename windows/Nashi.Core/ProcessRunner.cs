using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Nashi.Core;

public sealed record OperationProgress(double? Fraction, string Label);
public sealed record ProcessResult(string Output, string Error);

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments,
        CancellationToken token = default, Action<string>? outputLine = null, string? standardInput = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException("A fully qualified tool path is required.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        var values = arguments.ToList();
        var toolName = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
        if (toolName == "ffprobe")
        {
            if (!values.Contains("-protocol_whitelist"))
            { start.ArgumentList.Add("-protocol_whitelist"); start.ArgumentList.Add("file,pipe,crypto,data"); }
            foreach (var value in values) start.ArgumentList.Add(value);
        }
        else if (toolName == "ffmpeg")
        {
            var whitelisted = false;
            for (var index = 0; index < values.Count; index++)
            {
                var value = values[index];
                if (value == "-protocol_whitelist" && index + 1 < values.Count)
                {
                    start.ArgumentList.Add(value);
                    start.ArgumentList.Add(values[++index]);
                    whitelisted = true;
                }
                else if (value == "-i" && index + 1 < values.Count)
                {
                    if (!whitelisted) { start.ArgumentList.Add("-protocol_whitelist"); start.ArgumentList.Add("file,pipe,crypto,data"); }
                    start.ArgumentList.Add(value);
                    start.ArgumentList.Add(values[++index]);
                    whitelisted = false;
                }
                else start.ArgumentList.Add(value);
            }
        }
        else foreach (var value in values) start.ArgumentList.Add(value);
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new IOException("The processing tool could not start.");
        JobObjectTracker.Track(process);
        using var cancellation = token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var stdoutText = new StringBuilder(); var stderrText = new StringBuilder();
        var stdout = DrainAsync(process.StandardOutput, outputLine, stdoutText);
        var stderr = DrainAsync(process.StandardError, null, stderrText);
        Exception? stdinException = null;
        try
        {
            if (standardInput is not null)
            {
                try
                {
                    await process.StandardInput.WriteAsync(standardInput.AsMemory(), token).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    stdinException = ex;
                }
            }
            try { process.StandardInput.Close(); } catch { }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Kill can fail (access denied, already exiting); never wait unbounded for a cancelled tool. The output
            // readers get the same grace and are observed either way, so disposing the process never leaves a faulted read behind.
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            var drains = Task.WhenAll(stdout, stderr);
            _ = drains.ContinueWith(task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try { await drains.WaitAsync(grace.Token).ConfigureAwait(false); } catch (OperationCanceledException) { } catch (IOException) { } catch (ObjectDisposedException) { }
            throw new OperationCanceledException(token);
        }
        string[] results;
        var drained = Task.WhenAll(stdout, stderr);
        try { results = await drained.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false); }
        catch (Exception error) when (error is TimeoutException || error is OperationCanceledException && token.IsCancellationRequested)
        {
            // The tool has exited, but a helper it started (a browser renderer, soffice.bin, ffmpeg under yt-dlp) can still hold
            // the output pipes open. Return with the output that already arrived. Closing our ends releases the pipes once the
            // pending reads end; a read blocked on a helper that never exits keeps its pool thread until that helper exits.
            try { process.StandardOutput.Close(); } catch (Exception closeError) when (closeError is IOException or ObjectDisposedException or InvalidOperationException) { }
            try { process.StandardError.Close(); } catch (Exception closeError) when (closeError is IOException or ObjectDisposedException or InvalidOperationException) { }
            try { await drained.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { }
            _ = drained.ContinueWith(task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            token.ThrowIfCancellationRequested();
            lock (stdoutText) lock (stderrText) results = [stdoutText.ToString(), stderrText.ToString()];
        }
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new IOException(string.IsNullOrWhiteSpace(results[1]) ? "The processing tool failed." : ErrorTail(results[1]));
        if (stdinException is not null) throw stdinException;
        return new(results[0], results[1]);
    }

    // The last 6,000 characters of a tool's error output, starting at a whole line as the Mac keeps yt-dlp's details: a cut line
    // can be a progress fragment or the end of a signed link. Without a later line break the character cut stays.
    private static string ErrorTail(string error)
    {
        var cut = Math.Max(0, error.Length - 6000);
        if (cut > 0 && error[cut - 1] != '\n' && error.IndexOf('\n', cut) is var newline and >= 0 && !string.IsNullOrWhiteSpace(error[(newline + 1)..])) cut = newline + 1;
        return error[cut..].Trim();
    }

    private static async Task<string> DrainAsync(StreamReader stream, Action<string>? onLine, StringBuilder capture)
    {
        var line = new StringBuilder(); var buffer = new char[4096];
        while (true)
        {
            int count;
            // Closing the reader after a timeout ends the read with one of these; the output so far is kept.
            try { count = await stream.ReadAsync(buffer).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { break; }
            if (count == 0) break;
            lock (capture)
            {
                capture.Append(buffer, 0, count);
                if (capture.Length > 2_000_000) capture.Remove(0, capture.Length - 2_000_000);
            }
            if (onLine is null) continue;
            for (var index = 0; index < count; index++)
            {
                var character = buffer[index];
                // A failing progress callback must not stop this reader: the tool would then block on a full pipe and hang.
                if (character == '\n') { try { onLine(line.ToString().TrimEnd('\r')); } catch (Exception) { } line.Clear(); }
                else if (line.Length < 16_384) line.Append(character);
            }
        }
        if (onLine is not null && line.Length > 0) { try { onLine(line.ToString()); } catch (Exception) { } }
        lock (capture) return capture.ToString();
    }
}

public sealed class FFmpegProgress(double? duration, Action<OperationProgress> report, string label)
{
    private double last;
    public void ReadLine(string line)
    {
        const string prefix = "out_time_us=";
        if (duration is not > 0 || !double.IsFinite(duration.Value) || !line.StartsWith(prefix, StringComparison.Ordinal) ||
            !double.TryParse(line[prefix.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var microseconds) ||
            !double.IsFinite(microseconds) || microseconds < 0) return;
        var fraction = Math.Min(.995, microseconds / 1_000_000 / duration.Value);
        if (fraction <= last) return;
        last = fraction; report(new(fraction, label));
    }
}

internal static class JobObjectTracker
{
    private static readonly IntPtr JobHandle = InitJob();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Process, byte> FallbackProcesses = new();
    private static int exitRegistered;
    private static void EnsureExitHandler()
    {
        if (System.Threading.Interlocked.Exchange(ref exitRegistered, 1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var p in FallbackProcesses.Keys)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
                catch { }
            }
        };
    }
    private static IntPtr InitJob()
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        try
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = 0x2000 // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };
            var length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(job, 9, ptr, (uint)length))
                {
                    CloseHandle(job);
                    return IntPtr.Zero;
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
            return job;
        }
        catch { return IntPtr.Zero; }
    }
    internal static void Track(Process process)
    {
        if (JobHandle != IntPtr.Zero)
        {
            try
            {
                if (!process.HasExited && AssignProcessToJobObject(JobHandle, process.Handle))
                    return;
                var error = Marshal.GetLastWin32Error();
                Trace.TraceWarning("Failed to assign process to job object: Win32 error {0}.", error);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Exception assigning process to job object: {0}.", ex.Message);
            }
        }
        try
        {
            if (process.HasExited) return;
            EnsureExitHandler();
            FallbackProcesses.TryAdd(process, 0);
            try
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) => FallbackProcesses.TryRemove(process, out _);
            }
            catch { }
            if (process.HasExited) FallbackProcesses.TryRemove(process, out _);
        }
        catch { }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryLimit, PeakJobMemoryLimit;
    }
}
