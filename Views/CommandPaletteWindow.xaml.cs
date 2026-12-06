using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

/// <summary>Ctrl+Shift+P: all commands, searchable by any part of the name</summary>
public partial class CommandPaletteWindow : Window
{
    private readonly IReadOnlyList<CommandInfo> _all;
    private bool _closing;
    public CommandInfo? Selected { get; private set; }

    public CommandPaletteWindow(IReadOnlyList<CommandInfo> commands)
    {
        InitializeComponent();
        _all = commands;
        List.ItemsSource = _all;
        List.SelectedIndex = 0;
        Loaded += (_, _) => QueryBox.Focus();
        Closing += (_, _) => _closing = true;
        Deactivated += (_, _) => { if (!_closing) Close(); };
    }

    private static bool Matches(CommandInfo c, string[] words)
    {
        var hay = (c.Group + " " + c.Name + " " + c.Gesture).ToLowerInvariant();
        return words.All(w => hay.Contains(w));
    }

    private void OnQuery(object sender, TextChangedEventArgs e)
    {
        var words = QueryBox.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List.ItemsSource = words.Length == 0 ? _all : _all.Where(c => Matches(c, words)).ToList();
        List.SelectedIndex = 0;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                List.SelectedIndex = Math.Min(List.Items.Count - 1, List.SelectedIndex + 1);
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up:
                List.SelectedIndex = Math.Max(0, List.SelectedIndex - 1);
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                OnRun(this, e);
                e.Handled = true;
                break;
            case Key.Escape:
                if (!_closing) Close();
                e.Handled = true;
                break;
        }
    }

    private void OnRun(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not CommandInfo c) return;
        Selected = c;
        if (!_closing) Close();
    }
}
