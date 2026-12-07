using System.Text.Json;

namespace NovaCommander.Services;

/// <summary>Shelf: files collected from anywhere, to copy, move or pack them together later</summary>
public sealed class ShelfStore
{
    private readonly List<string> _items = new();
    private readonly string? _file;

    public ShelfStore(string? file = null)
    {
        _file = file;
        if (file is null) return;
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) is { } list)
                foreach (var p in list) AddCore(p);
        }
        catch { }
    }

    public IReadOnlyList<string> Items => _items;
    public int Count => _items.Count;

    /// <summary>Adds paths that are not on the shelf yet; returns how many were added</summary>
    public int Add(IEnumerable<string> paths)
    {
        int n = 0;
        foreach (var p in paths) if (AddCore(p)) n++;
        if (n > 0) Save();
        return n;
    }

    private bool AddCore(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        if (path.Length == 0 || _items.Contains(path, StringComparer.OrdinalIgnoreCase)) return false;
        _items.Add(path);
        return true;
    }

    public int Remove(IEnumerable<string> paths)
    {
        var set = paths.Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = _items.RemoveAll(set.Contains);
        if (n > 0) Save();
        return n;
    }

    public void Clear()
    {
        if (_items.Count == 0) return;
        _items.Clear();
        Save();
    }

    /// <summary>Drops items that no longer exist; returns how many were dropped</summary>
    public int Prune()
    {
        int n = _items.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
        if (n > 0) Save();
        return n;
    }

    /// <summary>Follows a rename or move made in the app</summary>
    public void Move(string from, string to)
    {
        from = Path.TrimEndingDirectorySeparator(from);
        to = Path.TrimEndingDirectorySeparator(to);
        string prefix = from + Path.DirectorySeparatorChar;
        bool changed = false;
        for (int i = 0; i < _items.Count; i++)
        {
            var p = _items[i];
            if (p.Equals(from, StringComparison.OrdinalIgnoreCase)) { _items[i] = to; changed = true; }
            else if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { _items[i] = to + p[from.Length..]; changed = true; }
        }
        if (changed) Save();
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_items));
        }
        catch { }
    }
}
