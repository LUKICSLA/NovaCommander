using System.Text.Json;

namespace NovaCommander.Services;

/// <summary>Color labels for files and folders, kept in labels.json next to the settings</summary>
public static class LabelStore
{
    public static readonly IReadOnlyList<string> Colors = new[] { "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Gray" };

    private static readonly object Gate = new();
    private static Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    private static string? _file;
    private static Timer? _saveTimer;

    public static int Count { get { lock (Gate) return _map.Count; } }

    public static void Load(string file)
    {
        lock (Gate)
        {
            _file = file;
            try
            {
                var data = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) : null;
                _map = new Dictionary<string, string>(data ?? new(), StringComparer.OrdinalIgnoreCase);
            }
            catch { _map = new(StringComparer.OrdinalIgnoreCase); }
        }
    }

    public static string? Get(string path)
    {
        lock (Gate) return _map.Count > 0 && _map.TryGetValue(Path.TrimEndingDirectorySeparator(path), out var c) ? c : null;
    }

    /// <summary>Sets or (null) removes a label</summary>
    public static void Set(string path, string? color)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        lock (Gate)
        {
            if (color is null) _map.Remove(path);
            else _map[path] = color;
        }
        ScheduleSave();
    }

    /// <summary>Keeps labels when a file or folder is renamed or moved</summary>
    public static void Move(string from, string to)
    {
        from = Path.TrimEndingDirectorySeparator(from);
        to = Path.TrimEndingDirectorySeparator(to);
        bool changed = false;
        lock (Gate)
        {
            if (_map.Count == 0) return;
            string prefix = from + Path.DirectorySeparatorChar;
            foreach (var key in _map.Keys.Where(k => k.Equals(from, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var color = _map[key];
                _map.Remove(key);
                _map[to + key[from.Length..]] = color;
                changed = true;
            }
        }
        if (changed) ScheduleSave();
    }

    /// <summary>All labeled paths (optionally of one color) that still exist</summary>
    public static List<(string Path, string Color)> All(string? color = null)
    {
        List<KeyValuePair<string, string>> items;
        lock (Gate) items = _map.ToList();
        return items.Where(kv => color is null || kv.Value.Equals(color, StringComparison.OrdinalIgnoreCase))
            .Where(kv => File.Exists(kv.Key) || Directory.Exists(kv.Key))
            .Select(kv => (kv.Key, kv.Value))
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ScheduleSave()
    {
        _saveTimer ??= new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(800, Timeout.Infinite);
    }

    public static void Save()
    {
        string? file;
        string json;
        lock (Gate)
        {
            file = _file;
            if (file is null) return;
            json = JsonSerializer.Serialize(_map, new JsonSerializerOptions { WriteIndented = true });
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", json);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch { }
    }
}
