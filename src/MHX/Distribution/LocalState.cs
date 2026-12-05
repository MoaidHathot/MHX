using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace MHX.Distribution;

// Small installation-owned records. Readers see the old or new complete JSON.
internal static class LocalState
{
    public static bool Exists(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new MhxException("Expected a regular installation file; refusing a directory or symbolic link.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static T Read<T>(string path, JsonTypeInfo<T> type) where T : class
    {
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        byte[] buffer = new byte[8193];
        int count = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (count == buffer.Length) throw new MhxException("Installation record exceeds its size limit.");
        try { return JsonSerializer.Deserialize(buffer.AsSpan(0, count), type) ?? throw new MhxException("Invalid installation record."); }
        catch (JsonException) { throw new MhxException("Invalid installation record."); }
    }

    public static void Write<T>(string path, T value, JsonTypeInfo<T> type, bool overwrite = true)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, type);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
    }
}
