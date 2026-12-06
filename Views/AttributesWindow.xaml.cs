using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NovaCommander.Models;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

/// <summary>Alt+A: bulk attributes and timestamps</summary>
public partial class AttributesWindow : ToolWindow
{
    private readonly IReadOnlyList<FileItem> _items;
    private readonly PanelViewModel _panel;

    public AttributesWindow(IReadOnlyList<FileItem> items, PanelViewModel panel)
    {
        InitializeComponent();
        _items = items;
        _panel = panel;
        InfoText.Text = items.Count == 1 ? items[0].FullPath : $"{Format.Items(items.Count)} v {panel.CurrentPath}";
        Init(ReadOnlyCheck, FileAttributes.ReadOnly);
        Init(ArchiveCheck, FileAttributes.Archive);
        Init(HiddenCheck, FileAttributes.Hidden);
        Init(SystemCheck, FileAttributes.System);
        DateBox.Text = Format.DateLong(items.Count == 1 ? items[0].Modified : DateTime.Now);
        RecursiveCheck.Visibility = items.Any(i => i.IsDirectory) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Init(CheckBox cb, FileAttributes a)
    {
        int on = _items.Count(i => (i.Attributes & a) != 0);
        cb.IsChecked = on == 0 ? false : on == _items.Count ? true : null;
    }

    private void OnNow(object sender, RoutedEventArgs e) => DateBox.Text = Format.DateLong(DateTime.Now);

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        DateTime? date = null;
        if (DateCheck.IsChecked == true)
        {
            if (!DateTime.TryParseExact(DateBox.Text.Trim(), "G", CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var d) &&
                !DateTime.TryParse(DateBox.Text.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out d))
            {
                StatusText.Text = "⚠ Invalid date (e.g. " + Format.DateLong(DateTime.Now) + ")";
                return;
            }
            date = d;
        }
        var changes = new (FileAttributes Attr, bool? Value)[]
        {
            (FileAttributes.ReadOnly, ReadOnlyCheck.IsChecked), (FileAttributes.Archive, ArchiveCheck.IsChecked),
            (FileAttributes.Hidden, HiddenCheck.IsChecked), (FileAttributes.System, SystemCheck.IsChecked)
        };
        bool recursive = RecursiveCheck.IsChecked == true;
        bool created = CreatedCheck.IsChecked == true;
        var paths = _items.Select(i => i.FullPath).ToList();

        int errors = 0, count = 0;
        await Task.Run(() =>
        {
            IEnumerable<string> All()
            {
                foreach (var p in paths)
                {
                    yield return p;
                    if (recursive && Directory.Exists(p))
                        foreach (var e in DirectoryReader.Walk(p)) yield return e.FullPath;
                }
            }
            foreach (var p in All())
            {
                try
                {
                    var a = File.GetAttributes(p);
                    var n = a;
                    foreach (var (attr, val) in changes)
                    {
                        if (val == true) n |= attr;
                        else if (val == false) n &= ~attr;
                    }
                    // set the date before Read-only
                    if (date is { } dt)
                    {
                        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(p, a & ~FileAttributes.ReadOnly);
                        if ((a & FileAttributes.Directory) != 0) { Directory.SetLastWriteTime(p, dt); if (created) Directory.SetCreationTime(p, dt); }
                        else { File.SetLastWriteTime(p, dt); if (created) File.SetCreationTime(p, dt); }
                    }
                    if (n != a || date is not null) File.SetAttributes(p, n);
                    count++;
                }
                catch { errors++; }
            }
        });
        await _panel.RefreshAsync();
        if (errors == 0) Close();
        else StatusText.Text = $"Changed: {count}, errors: {errors}";
    }
}
