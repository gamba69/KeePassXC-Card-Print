using System.Text;

namespace KeePassXCCardPrint.Services;

/// <summary>Process-local serialization for configuration snapshots and atomic file writes.
/// Never hold SyncRoot across network I/O or an await. Existing file formats are unchanged.</summary>
internal static class ConfigurationFile
{
    internal static object SyncRoot { get; } = new();
    private const int Attempts = 5;

    private static bool IsTransient(Exception ex) =>
        (ex is IOException or UnauthorizedAccessException) &&
        ((uint)ex.HResult is 0x80070005u or 0x80070020u or 0x80070021u);

    internal static T Retry<T>(Func<T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception ex) when (attempt < Attempts - 1 && IsTransient(ex))
            { Thread.Sleep(40 << attempt); }
        }
    }

    internal static byte[] ReadAllBytes(string path, int maximum = int.MaxValue)
    {
        lock (SyncRoot)
            return Retry(() => ReadCore(path, maximum));
    }

    private static byte[] ReadCore(string path, int maximum)
    {
        // Configuration writers replace the directory entry; readers may finish
        // reading the old complete version without denying deletion on Windows.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        if (stream.Length > maximum || stream.Length > Array.MaxLength)
            throw new IOException("Configuration file exceeds its size limit.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Configuration changed during read.");
        return bytes;
    }

    internal static void WriteText(string path, string text, bool overwrite = true) =>
        Write(path, Encoding.UTF8.GetBytes(text), overwrite);

    internal static void Write(string path, byte[] bytes, bool overwrite = true)
    {
        lock (SyncRoot)
        {
            // Avoid a rename (and watcher event) when the file is identical.
            // Only ignore an absent file; access errors must not be treated as absence.
            if (overwrite && Retry(() => HasSameContent(path, bytes))) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(bytes);
                Retry(() => { File.Move(temp, path, overwrite); return true; });
            }
            finally
            {
                // A failed replacement never deletes the previous file or masks the original error.
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { CloudSyncDiagnostics.Record("configuration-temp-cleanup", ex); }
            }
        }
    }

    private static bool HasSameContent(string path, byte[] bytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            if (stream.Length != bytes.Length) return false;
            byte[] buffer = new byte[Math.Min(bytes.Length, 8192)];
            for (int offset = 0; offset < bytes.Length;)
            {
                int count = Math.Min(buffer.Length, bytes.Length - offset);
                stream.ReadExactly(buffer.AsSpan(0, count));
                if (!buffer.AsSpan(0, count).SequenceEqual(bytes.AsSpan(offset, count))) return false;
                offset += count;
            }
            return stream.ReadByte() == -1;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static void Delete(string path)
    {
        lock (SyncRoot)
            Retry(() =>
            {
                try { File.Delete(path); }
                catch (DirectoryNotFoundException) { }
                return true;
            });
    }
}
