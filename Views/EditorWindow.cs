using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Search;
using NovaCommander.Services;
using NovaCommander.Services.Arma;

namespace NovaCommander.Views;

/// <summary>F4: built-in text editor with syntax highlighting, line numbers, find (Ctrl+F, F3)
/// and saving in the file's original encoding</summary>
public sealed class EditorWindow : ToolWindow
{
    public const long MaxSize = 64L << 20;

    private readonly string _path;
    private readonly TextEditor _editor;
    private readonly TextBlock _status;
    private readonly TextBlock _encodingText;
    private readonly CheckBox _wrap;
    private Encoding _encoding = new UTF8Encoding(false);
    private bool _readOnly;
    private string _eol = "CRLF";

    /// <summary>True when the file was saved at least once</summary>
    public bool Saved { get; private set; }

    public EditorWindow(string path)
    {
        _path = path;
        Title = Path.GetFileName(path) + " - Editor";
        Glyph = "";
        Width = 1000;
        Height = 720;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize;
        CloseOnEscape = false; // Esc closes the find panel first

        _editor = new TextEditor
        {
            ShowLineNumbers = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(6, 4, 6, 4),
            FontSize = 13,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _editor.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
        _editor.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        _editor.SetResourceReference(TextEditor.LineNumbersForegroundProperty, "TextSecondary");
        _editor.TextArea.Caret.CaretBrush = (Brush?)TryFindResource("TextPrimary") ?? Brushes.White;
        _editor.Options.HighlightCurrentLine = true;
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.ConvertTabsToSpaces = false;
        SearchPanel.Install(_editor);

        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        _encodingText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        _encodingText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        _wrap = new CheckBox { Content = "Wrap", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "Wrap long lines (Alt+Z)" };
        _wrap.Click += (_, _) => _editor.WordWrap = _wrap.IsChecked == true;
        var save = new Button { Content = "Save", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Ctrl+S" };
        save.Click += (_, _) => Save();
        var find = new Button { Content = "Find", ToolTip = "Ctrl+F; F3 = next, Shift+F3 = previous" };
        find.Click += (_, _) => { _editor.Focus(); ApplicationCommands.Find.Execute(null, _editor.TextArea); };

        var bar = new DockPanel { Margin = new Thickness(12, 4, 12, 6), LastChildFill = true };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_wrap);
        right.Children.Add(save);
        right.Children.Add(find);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(_encodingText);
        bar.Children.Add(_status);
        DockPanel.SetDock(_encodingText, Dock.Right);

        var frame = new Border { Margin = new Thickness(12, 0, 12, 12), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _editor };
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBackground");
        frame.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(frame);
        Content = root;

        _editor.TextChanged += (_, _) => UpdateStatus();
        _editor.TextArea.Caret.PositionChanged += (_, _) => UpdateStatus();
        PreviewKeyDown += OnKey;
        KeyDown += (_, e) =>
        {
            // Esc that the find panel didn't use closes the editor
            if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Close(); }
        };
        Loaded += (_, _) => { Load(); _editor.Focus(); };
    }

    private void Load()
    {
        try
        {
            var data = File.ReadAllBytes(_path);
            if (RapConfig.IsRapified(data))
            {
                // a binarized config is shown as text, but saving text would replace the binary file
                _editor.Text = RapConfig.ToText(data);
                _editor.SyntaxHighlighting = Syntax.For("config.cpp");
                SetReadOnly("binarized config - read-only (use \"Debinarize\" to get an editable .cpp)");
                return;
            }
            _encoding = TextPreview.Detect(data);
            int bom = _encoding.GetPreamble().Length;
            if (bom > 0 && !data.AsSpan().StartsWith(_encoding.GetPreamble())) bom = 0;
            _editor.Text = _encoding.GetString(data, bom, data.Length - bom);
            _eol = _editor.Text.Contains("\r\n") || !_editor.Text.Contains('\n') ? "CRLF" : "LF";
            _editor.SyntaxHighlighting = Syntax.For(_path);
            _editor.IsModified = false;
            _editor.Document.UndoStack.ClearAll();
            if ((File.GetAttributes(_path) & FileAttributes.ReadOnly) != 0) SetReadOnly("the file is read-only");
            _encodingText.Text = DescribeEncoding(_encoding);
        }
        catch (Exception ex)
        {
            _editor.Text = "";
            SetReadOnly("could not be opened: " + ex.Message);
        }
        UpdateStatus();
    }

    private void SetReadOnly(string why)
    {
        _readOnly = true;
        _editor.IsReadOnly = true;
        _encodingText.Text = why;
    }

    private static string DescribeEncoding(Encoding e) =>
        e is UTF8Encoding u ? (u.GetPreamble().Length > 0 ? "UTF-8 with BOM" : "UTF-8")
        : e.CodePage == 1200 ? "UTF-16 LE" : e.CodePage == 1201 ? "UTF-16 BE" : $"{e.WebName.ToUpperInvariant()} ({e.CodePage})";

    private void UpdateStatus()
    {
        var c = _editor.TextArea.Caret;
        _status.Text = $"Ln {c.Line}, Col {c.Column}  •  {_editor.Document.LineCount} lines  •  {_eol}" + (_editor.IsModified ? "  •  modified" : "");
        Title = (_editor.IsModified ? "● " : "") + Path.GetFileName(_path) + " - Editor";
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.S && mods == ModifierKeys.Control) { Save(); e.Handled = true; }
        else if (e.SystemKey == Key.Z && mods == ModifierKeys.Alt) { _wrap.IsChecked = _wrap.IsChecked != true; _editor.WordWrap = _wrap.IsChecked == true; e.Handled = true; }
    }

    /// <summary>Writes the text in the original encoding (and BOM); offers UTF-8 when characters would be lost</summary>
    private bool Save()
    {
        if (_readOnly) return false;
        var text = _editor.Text;
        var enc = _encoding;
        if (enc is not UTF8Encoding && enc.CodePage is not (1200 or 1201) && enc.GetString(enc.GetBytes(text)) != text)
        {
            var (choice, _) = ModernDialog.ShowCore(this, "Save", $"Some characters can't be stored in {DescribeEncoding(enc)}.\nSave as UTF-8 instead?",
                null, 0, 1, new[] { "Save as UTF-8", "Cancel" }, -1);
            if (choice != 0) return false;
            enc = new UTF8Encoding(false);
        }
        try
        {
            var body = enc.GetBytes(text);
            var bom = enc.GetPreamble();
            var tmp = _path + ".nc-save";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bom);
                fs.Write(body);
                fs.Flush(true);
            }
            File.Move(tmp, _path, true); // never leaves a half-written file
            _encoding = enc;
            _encodingText.Text = DescribeEncoding(enc);
            _editor.IsModified = false;
            Saved = true;
            UpdateStatus();
            return true;
        }
        catch (Exception ex)
        {
            try { File.Delete(_path + ".nc-save"); } catch { }
            ModernDialog.ShowCore(this, "The file could not be saved", ex.Message, null, 0, 0, new[] { "OK" }, -1);
            return false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _readOnly || !_editor.IsModified) return;
        var (choice, _) = ModernDialog.ShowCore(this, "Editor", $"Save changes to \"{Path.GetFileName(_path)}\"?",
            null, 0, 2, new[] { "Save", "Don't save", "Cancel" }, -1);
        if (choice is 2 or < 0 || (choice == 0 && !Save())) e.Cancel = true;
    }

    /// <summary>True for files the editor should open (text, not too large)</summary>
    public static bool CanEdit(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > MaxSize) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var probe = new byte[(int)Math.Min(8192, fi.Length)];
            int n = fs.ReadAtLeast(probe, probe.Length, throwOnEndOfStream: false);
            return RapConfig.IsRapified(probe.AsSpan(0, n)) || TextPreview.LooksLikeText(probe.AsSpan(0, n));
        }
        catch { return false; }
    }
}
