using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeUsage.Services;

// Native WINDOWPLACEMENT coordinates are workspace coordinates, not WPF device-independent units.
public sealed record WindowPlacementData(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] int Left,
    [property: JsonRequired] int Top,
    [property: JsonRequired] int Right,
    [property: JsonRequired] int Bottom,
    [property: JsonRequired] bool Maximized)
{
    [JsonIgnore]
    public bool IsValid => SchemaVersion == 1
        && Math.Abs((long)Left) <= 10_000_000 && Math.Abs((long)Top) <= 10_000_000
        && Math.Abs((long)Right) <= 10_000_000 && Math.Abs((long)Bottom) <= 10_000_000
        && (long)Right - Left is > 0 and <= 100_000
        && (long)Bottom - Top is > 0 and <= 100_000;

    public static WindowPlacementData? FromNative(int left, int top, int right, int bottom,
        uint showCommand, uint flags, bool lastNonMinimizedMaximized = false)
    {
        // Never reopen minimized. A minimized formerly-maximized window retains its restore state.
        var minimized = showCommand is 2 or 6 or 7 or 11;
        var result = new WindowPlacementData(1, left, top, right, bottom,
            showCommand == 3 || (minimized && (lastNonMinimizedMaximized || (flags & 2) != 0)));
        return result.IsValid ? result : null;
    }
}

public sealed class WindowPlacementStore
{
    private const int MaximumBytes = 4096;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };
    private readonly string _path;
    private bool _savingSuppressed;

    public WindowPlacementStore(string? path = null) => _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeUsage", "window-placement.json");

    public WindowPlacementData? Load()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length <= 0 || stream.Length > MaximumBytes) return null;
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) return null;
            var data = document.RootElement.Deserialize<WindowPlacementData>(Json);
            return data is { IsValid: true } ? data : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public bool Save(WindowPlacementData data)
    {
        if (_savingSuppressed || !data.IsValid) return false;
        string? pending = null;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            Directory.CreateDirectory(directory);
            pending = Path.Combine(directory, ".window-placement-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
        finally
        {
            // Only the temporary file created by this call is eligible for cleanup.
            if (pending is not null)
                try { File.Delete(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public bool Reset()
    {
        _savingSuppressed = true;
        try { File.Delete(_path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
