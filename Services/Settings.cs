using System.Text.Json;
using System.Windows;
using NovaCommander.Native;
using NovaCommander.Services.Vfs;

namespace NovaCommander.Services;

public sealed class Settings
{
    public bool DarkTheme { get; set; } = true;
    public string LeftPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string RightPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public List<string> LeftTabs { get; set; } = new();
    public List<string> RightTabs { get; set; } = new();
    public int LeftTab { get; set; }
    public int RightTab { get; set; }
    public bool ShowHidden { get; set; }
    public int Parallelism { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    public double Width { get; set; } = 1320;
    public double Height { get; set; } = 820;
    public bool Maximized { get; set; }
    public List<string> Bookmarks { get; set; } = new();
    public List<ServerProfile> Servers { get; set; } = new();
    public List<HashAlgo> HashAlgos { get; set; } = new() { HashAlgo.SHA256 };
    public string LastSelectMask { get; set; } = "*.*";
    public List<string> CommandHistory { get; set; } = new();

    /// <summary>Update source: GitHub repo URL or a URL/folder with releases.win.json</summary>
    public string UpdateFeed { get; set; } = DefaultUpdateFeed;

    /// <summary>Default update source (GitHub Releases)</summary>
    public const string DefaultUpdateFeed = "https://github.com/LUKICSLA/NovaCommander";

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveUpdateFeed => string.IsNullOrWhiteSpace(UpdateFeed) ? DefaultUpdateFeed : UpdateFeed;
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>Path to svn.exe; empty = auto-detect</summary>
    public string SvnPath { get; set; } = "";
    public List<string> SvnMessages { get; set; } = new();

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NovaCommander", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true); // atomic write, crash-safe
        }
        catch { }
    }
}

public static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;
    public static event Action? ThemeChanged;

    public static void Apply(bool dark)
    {
        IsDark = dark;
        var dicts = Application.Current.Resources.MergedDictionaries;
        var uri = new Uri($"pack://application:,,,/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute);
        var newDict = new ResourceDictionary { Source = uri };
        if (dicts.Count > 0) dicts[0] = newDict; else dicts.Add(newDict);

        foreach (Window w in Application.Current.Windows)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero) Win32.ApplyWindowStyle(hwnd, dark);
        }
        ThemeChanged?.Invoke();
    }
}
