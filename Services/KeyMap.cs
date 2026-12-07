namespace NovaCommander.Services;

/// <summary>Shortcut strings like "Ctrl+Shift+K" (no WPF types, so it can be tested)</summary>
public static class KeyMap
{
    /// <summary>Canonical form: modifiers in the order Ctrl, Alt, Shift, Win, then the key</summary>
    public static string Normalize(string gesture)
    {
        var parts = gesture.Split('+', StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToList();
        if (gesture.EndsWith("++")) parts.Add("+"); // "Ctrl++"
        if (parts.Count == 0) return "";
        string key = parts[^1];
        var mods = parts.Take(parts.Count - 1).Select(m => m.ToLowerInvariant() switch
        {
            "control" or "ctrl" => "Ctrl",
            "alt" => "Alt",
            "shift" => "Shift",
            "win" or "windows" => "Win",
            _ => m
        }).Distinct().OrderBy(m => m switch { "Ctrl" => 0, "Alt" => 1, "Shift" => 2, "Win" => 3, _ => 4 });
        if (key.Length == 1 || (key.Length <= 3 && key[0] is 'f' or 'F' && key[1..].All(char.IsDigit))) key = key.ToUpperInvariant();
        return string.Join("+", mods.Append(key));
    }

    /// <summary>Whether a shortcut may run while typing in a text box (needs Ctrl, Alt or an F-key)</summary>
    public static bool AllowedWhileTyping(string gesture) =>
        gesture.StartsWith("Ctrl+") || gesture.StartsWith("Alt+") ||
        (gesture.Split('+')[^1] is { Length: >= 2 } k && k[0] == 'F' && char.IsDigit(k[1]));
}
