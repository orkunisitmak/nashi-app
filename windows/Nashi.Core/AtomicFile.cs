using System.Text;

namespace Nashi.Core;

public static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full) ?? throw new ArgumentException("A file path is required.");
        Directory.CreateDirectory(directory);
        var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(contents);
                writer.Flush();
                stream.Flush(true);
            }
            // Antivirus scanners, OneDrive and the search indexer briefly hold settings and history files open;
            // a few short retries keep a save from failing on that sharing violation.
            for (var attempt = 1; ; attempt++)
            {
                try { File.Move(temporary, full, true); break; }
                catch (Exception error) when (attempt < 5 && error is IOException or UnauthorizedAccessException) { Thread.Sleep(100 * attempt); }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }
    }

    /// Reads a settings or history file that an antivirus scan or the search indexer may hold for a moment at startup.
    public static string ReadAllText(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) when (attempt < 5) { Thread.Sleep(100 * attempt); }
        }
    }

    /// Deletes a work folder that may still be held for a moment by a just-exited tool, an antivirus scan or the search
    /// indexer. Retries briefly and never throws, so cleanup cannot replace the real result or a cancellation.
    public static void TryDeleteDirectory(string path)
    {
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { if (attempt < 5) Thread.Sleep(200); }
        }
    }

    public static void RecoverOrphan(string path, Func<string, bool>? validate = null, long? maxBytes = null)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        var name = Path.GetFileName(full);
        if (directory is null || !Directory.Exists(directory)) return;
        try
        {
            var orphan = Directory.EnumerateFiles(directory, name + ".*.tmp")
                .OrderByDescending(candidate => File.GetLastWriteTimeUtc(candidate))
                .FirstOrDefault(candidate => File.Exists(candidate) && IsValidJson(candidate, validate, maxBytes));
            if (orphan is null) return;
            if (!File.Exists(full)) File.Move(orphan, full);
            else if (File.GetLastWriteTimeUtc(orphan) > File.GetLastWriteTimeUtc(full))
            {
                // Rename rather than copy a damaged target, so a large one needs no
                // free space; if the second move fails, the next start finds no target
                // and moves the orphan into place.
                if (!IsValidJson(full, validate, maxBytes))
                {
                    File.Move(full, full + ".recovered-" + Guid.NewGuid().ToString("N"));
                    File.Move(orphan, full);
                }
                else File.Move(orphan, full, true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    public static string CreateTemporaryDirectory(string prefix)=>CreateTemporaryDirectory(prefix,Path.GetTempPath());

    public static string CreateTemporaryDirectory(string prefix,string parent)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(candidate);
                var info = new DirectoryInfo(candidate);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Temporary directory is a symbolic link.");
                return info.FullName;
            }
            catch (IOException) { }
        }
        throw new IOException("Could not create a private temporary directory.");
    }

    private static bool IsValidJson(string file, Func<string, bool>? validate, long? maxBytes)
    {
        try
        {
            if(maxBytes is not null && new FileInfo(file).Length>maxBytes.Value)return false;
            var contents = File.ReadAllText(file);
            System.Text.Json.JsonDocument.Parse(contents).Dispose();
            return validate?.Invoke(contents) ?? true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Text.Json.JsonException or ArgumentException or InvalidDataException or NotSupportedException)
        { return false; }
    }
}
