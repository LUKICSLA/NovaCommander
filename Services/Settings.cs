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
    public int LastPackFormat { get; set; }
    public List<string> CommandHistory { get; set; } = new();
    public Dictionary<string, FolderVisit> FolderVisits { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool VerifyCopy { get; set; }
    /// <summary>Copy large files (16 MB and more) through a block of RAM instead of CopyFileEx</summary>
    public bool RamBuffer { get; set; }
    /// <summary>Size of the RAM buffer in MB (capped at a quarter of the physical memory)</summary>
    public int RamBufferMb { get; set; } = 512;
    /// <summary>Daily log of operations, large-file copy speed and errors (DataFolder\Logs)</summary>
    public bool Logging { get; set; } = true;
    public int LogKeepDays { get; set; } = 30;
    /// <summary>Windows notification when an operation longer than 10 s finishes while the window is in the background</summary>
    public bool NotifyWhenDone { get; set; } = true;
    public bool IndexEnabled { get; set; } = true;
    /// <summary>Indexed drives; empty = all fixed drives</summary>
    public List<string> IndexDrives { get; set; } = new();
    /// <summary>Show folder sizes from the index right away</summary>
    public bool IndexFolderSizes { get; set; } = true;
    /// <summary>0 = check the saved index at every start; otherwise only when it is older than this</summary>
    public double IndexCheckAfterHours { get; set; }
    /// <summary>First index of NTFS drives from the master file table (one administrator prompt, only without a saved index)</summary>
    public bool IndexFastNtfs { get; set; } = true;
    public List<SmartFolder> SmartFolders { get; set; } = SmartFolder.Defaults();
    public bool GitEnabled { get; set; } = true;
    public List<Workspace> Workspaces { get; set; } = new();
    /// <summary>Custom shortcuts: "Group/Name" of a command -> shortcut text</summary>
    public Dictionary<string, string> KeyBindings { get; set; } = new();
    public List<CustomTool> CustomTools { get; set; } = new();
    /// <summary>Accent colors: Violet, Blue, Teal, Green, Orange, Pink, Red</summary>
    public string Accent { get; set; } = "Violet";
    /// <summary>Path to 7z.exe; empty = auto-detect</summary>
    public string SevenZipPath { get; set; } = "";
    /// <summary>Editor for F4; empty = built-in editor with syntax highlighting</summary>
    public string EditorPath { get; set; } = "";
    /// <summary>Arma 3 commands in the palette and PBO packing; null = on when Arma 3 Tools are installed</summary>
    public bool? ArmaEnabled { get; set; }
    /// <summary>Arma 3 Tools folder; empty = auto-detect (Steam)</summary>
    public string ArmaToolsPath { get; set; } = "";
    /// <summary>Last .biprivatekey used to sign PBOs</summary>
    public string ArmaPrivateKey { get; set; } = "";

    /// <summary>Update source (GitHub Releases); fixed, an old "UpdateFeed" in settings.json is ignored</summary>
    public const string DefaultUpdateFeed = "https://github.com/LUKICSLA/NovaCommander";

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveUpdateFeed => DefaultUpdateFeed;
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>"stable" = regular releases, "nightly" = automatic nightly builds</summary>
    public string UpdateChannel { get; set; } = UpdateService.Stable;

    /// <summary>Path to svn.exe; empty = auto-detect</summary>
    public string SvnPath { get; set; } = "";
    public List<string> SvnMessages { get; set; } = new();

    /// <summary>Portable mode: a "portable.txt" file next to the program keeps all settings and the index there</summary>
    public static bool IsPortable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    /// <summary>Folder for settings and the index cache</summary>
    public static string DataFolder { get; } = IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NovaCommander");

    private static readonly string FilePath = Path.Combine(DataFolder, "settings.json");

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

    /// <summary>Accent presets: diagonal gradient (3 stops), horizontal gradient (3 stops), solid color</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Accents = new Dictionary<string, string[]>
    {
        ["Violet"] = Array.Empty<string>(), // the theme's own colors
        ["Blue"] = new[] { "#93C5FD", "#3B82F6", "#22D3EE", "#3B82F6", "#6366F1", "#22D3EE", "#3B82F6" },
        ["Teal"] = new[] { "#5EEAD4", "#14B8A6", "#38BDF8", "#14B8A6", "#06B6D4", "#38BDF8", "#0D9488" },
        ["Green"] = new[] { "#86EFAC", "#22C55E", "#14B8A6", "#22C55E", "#84CC16", "#14B8A6", "#16A34A" },
        ["Orange"] = new[] { "#FDBA74", "#F97316", "#FACC15", "#F97316", "#EF4444", "#FACC15", "#EA580C" },
        ["Pink"] = new[] { "#F9A8D4", "#EC4899", "#A78BFA", "#EC4899", "#F43F5E", "#A78BFA", "#DB2777" },
        ["Red"] = new[] { "#FCA5A5", "#EF4444", "#F97316", "#EF4444", "#EC4899", "#F97316", "#DC2626" }
    };

    /// <summary>Overrides the accent brushes on top of the current theme</summary>
    public static void ApplyAccent(string name)
    {
        var res = Application.Current.Resources;
        foreach (var key in new[] { "AccentGradient", "AccentGradientH", "AccentBrush" }) res.Remove(key);
        if (!Accents.TryGetValue(name, out var c) || c.Length < 7) return;
        static System.Windows.Media.Color C(string hex) => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var diag = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        diag.GradientStops.Add(new System.Windows.Media.GradientStop(C(c[0]), 0));
        diag.GradientStops.Add(new System.Windows.Media.GradientStop(C(c[1]), 0.35));
        diag.GradientStops.Add(new System.Windows.Media.GradientStop(C(c[2]), 1));
        var hor = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        hor.GradientStops.Add(new System.Windows.Media.GradientStop(C(c[3]), 0));
        hor.GradientStops.Add(new System.Windows.Media.GradientStop(C(c[4]), 0.5));
        hor.GradientStops.Add(new System.Windows.Media.GradientStop(C(c[5]), 1));
        diag.Freeze();
        hor.Freeze();
        var solid = new System.Windows.Media.SolidColorBrush(C(c[6]));
        solid.Freeze();
        res["AccentGradient"] = diag;
        res["AccentGradientH"] = hor;
        res["AccentBrush"] = solid;
    }
}

/// <summary>Saved search that opens like a folder and always shows the current matches</summary>
public sealed class SmartFolder
{
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    /// <summary>Empty = all indexed drives; environment variables like %USERPROFILE% are expanded</summary>
    public string Folder { get; set; } = "";

    public static List<SmartFolder> Defaults() => new()
    {
        new() { Name = "Documents changed this week", Query = "ext:pdf,doc,docx,xls,xlsx,ppt,pptx,odt,ods,txt,md modified:<7d" },
        new() { Name = "Photos from the last 30 days", Query = "ext:jpg,jpeg,png,heic,webp,raw,dng modified:<30d" },
        new() { Name = "Big videos (over 1 GB)", Query = "ext:mp4,mkv,avi,mov,wmv,webm size:>1G" },
        new() { Name = "Installers and archives in Downloads", Query = "ext:exe,msi,zip,rar,7z,iso", Folder = @"%USERPROFILE%\Downloads" },
    };
}

public sealed class Workspace
{
    public string Name { get; set; } = "";
    public List<string> Left { get; set; } = new();
    public List<string> Right { get; set; } = new();
    public int LeftTab { get; set; }
    public int RightTab { get; set; }
    public bool LeftActive { get; set; } = true;
}
