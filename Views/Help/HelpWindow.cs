using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NovaCommander.Views.Help;

/// <summary>Window that can say which help topic fits what it shows right now (F1)</summary>
public interface IHelpContext
{
    /// <summary>"topic" or "topic#heading"</summary>
    string HelpTarget { get; }
}

/// <summary>
/// The built-in user guide: topics on the left, search across all topics (diacritics-insensitive, matches highlighted),
/// links between topics with Back, and context opening (F1) at a topic and heading
/// </summary>
internal sealed class HelpWindow : ToolWindow
{
    private static HelpWindow? _instance;
    private static bool _f1Registered;

    private readonly TextBox _search = new() { ToolTip = "Search all help topics (Ctrl+F)" };
    private readonly TextBlock _searchHint = new() { FontSize = 12, Margin = new Thickness(4, 6, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _nav = new();
    private readonly Button _back = new() { IsEnabled = false, Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 12, 4) };
    private readonly FlowDocumentScrollViewer _viewer = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsToolBarVisible = false,
        Focusable = true,
    };
    private readonly Stack<string> _history = new();
    private readonly Dictionary<string, string> _plain;
    private HelpTopic? _current;
    private bool _syncingNav;

    /// <summary>Opens (or brings to front) the Help window at "topic" or "topic#heading"</summary>
    public static void Open(Window? near, string target)
    {
        if (_instance is null)
        {
            _instance = new HelpWindow();
            var main = Application.Current.MainWindow;
            var anchor = near is { IsVisible: true, WindowState: WindowState.Normal } ? near
                : main is { IsVisible: true, WindowState: WindowState.Normal } ? main : null;
            if (anchor is not null)
            {
                _instance.WindowStartupLocation = WindowStartupLocation.Manual;
                _instance.Left = anchor.Left + Math.Max(0, (anchor.ActualWidth - _instance.Width) / 2) + 40;
                _instance.Top = anchor.Top + 40;
            }
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Navigate(target, addToHistory: _instance._current is not null);
        _instance.Activate();
    }

    /// <summary>Closes the Help window if it is open (when the main window closes)</summary>
    public static void CloseIfOpen() => _instance?.Close();

    /// <summary>F1 in every window except the main window (which decides itself): opens the topic for that window</summary>
    public static void RegisterF1()
    {
        if (_f1Registered) return;
        _f1Registered = true;
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler((sender, e) =>
        {
            if (e.Handled || e.Key != Key.F1 || Keyboard.Modifiers != ModifierKeys.None) return;
            if (sender is MainWindow || sender is not Window w) return;
            e.Handled = true;
            if (w is HelpWindow) return;
            Open(w, w is IHelpContext hc ? hc.HelpTarget : HelpContent.TopicForWindow(w.GetType().Name));
        }));
    }

    private HelpWindow()
    {
        Title = "Nova Commander Help";
        Glyph = "\uE897";
        Width = 1000;
        Height = Math.Min(740, SystemParameters.WorkArea.Height - 60);
        MinWidth = 680;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        CloseOnEscape = false;

        _plain = HelpContent.Topics.ToDictionary(t => t.Id, t => HelpRenderer.RemoveDiacritics(t.Title + " " + HelpRenderer.PlainText(t.Markdown)));

        // back button
        var backContent = new StackPanel { Orientation = Orientation.Horizontal };
        var backIcon = new TextBlock { Text = "\uE72B", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        backIcon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        backContent.Children.Add(backIcon);
        backContent.Children.Add(new TextBlock { Text = "Back", VerticalAlignment = VerticalAlignment.Center });
        _back.Content = backContent;
        _back.ToolTip = "Back (Alt+Left)";
        _back.Click += (_, _) => GoBack();

        // search box with a placeholder
        var placeholder = new TextBlock
        {
            Text = "Search help...",
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        _search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ApplySearch();
        };
        var searchHost = new Grid();
        searchHost.Children.Add(_search);
        searchHost.Children.Add(placeholder);
        _searchHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        _searchHint.Text = "Type to search all topics.";

        // topic list
        _nav.SetResourceReference(StyleProperty, "PaletteList");
        foreach (var t in HelpContent.Topics) _nav.Items.Add(NavItem(t));
        _nav.SelectionChanged += (_, _) =>
        {
            if (_syncingNav || _nav.SelectedItem is not ListBoxItem { Tag: HelpTopic t } || t == _current) return;
            Navigate(t.Id, addToHistory: true);
        };

        var top = new StackPanel();
        top.Children.Add(_back);
        top.Children.Add(searchHost);
        top.Children.Add(_searchHint);
        DockPanel.SetDock(top, Dock.Top);
        var left = new DockPanel();
        left.Children.Add(top);
        left.Children.Add(_nav);

        var leftCard = new Border { Width = 270, Padding = new Thickness(8), Child = left };
        leftCard.SetResourceReference(StyleProperty, "Card");
        leftCard.Padding = new Thickness(8);

        var rightCard = new Border { Padding = new Thickness(2), Child = _viewer, Margin = new Thickness(12, 0, 0, 0) };
        rightCard.SetResourceReference(StyleProperty, "Card");
        rightCard.Padding = new Thickness(2);

        var root = new DockPanel { Margin = new Thickness(14, 0, 14, 14) };
        DockPanel.SetDock(leftCard, Dock.Left);
        root.Children.Add(leftCard);
        root.Children.Add(rightCard);
        Content = root;

        PreviewKeyDown += OnKey;
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; } };
        Loaded += (_, _) => _search.Focus();
    }

    private static ListBoxItem NavItem(HelpTopic t)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = t.Icon, FontSize = 13, Width = 26, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = t.Title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 190 });
        return new ListBoxItem { Content = row, Tag = t };
    }

    /// <summary>Shows "topic", "topic#anchor", "topic:topic#anchor" or opens an http(s) link in the browser</summary>
    private void Navigate(string target, bool addToHistory)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            OpenExternal(target);
            return;
        }
        if (target.StartsWith("topic:", StringComparison.Ordinal)) target = target["topic:".Length..];
        var parts = target.Split('#', 2);
        var topic = HelpContent.Get(parts[0]);
        string? anchor = parts.Length > 1 ? parts[1] : null;

        if (addToHistory && _current is not null && (topic != _current || anchor is not null))
        {
            _history.Push(_current.Id);
            _back.IsEnabled = true;
        }
        ShowTopic(topic, anchor);
    }

    private void GoBack()
    {
        if (_history.Count == 0) return;
        ShowTopic(HelpContent.Get(_history.Pop()), null);
        _back.IsEnabled = _history.Count > 0;
    }

    /// <summary>Renders a topic (with the current search highlighted) and scrolls to the anchor or the top</summary>
    private void ShowTopic(HelpTopic topic, string? anchor)
    {
        _current = topic;
        var rendered = HelpRenderer.Render(topic.Markdown, _search.Text, target => Navigate(target, addToHistory: true));
        rendered.Document.SetResourceReference(System.Windows.Documents.FlowDocument.FontFamilyProperty, "UiFont");
        _viewer.Document = rendered.Document;
        Title = $"{topic.Title} - Nova Commander Help";

        _syncingNav = true;
        _nav.SelectedItem = _nav.Items.Cast<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, topic));
        if (_nav.SelectedItem is not null) _nav.ScrollIntoView(_nav.SelectedItem);
        _syncingNav = false;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (anchor is not null && rendered.Anchors.TryGetValue(anchor, out var block)) block.BringIntoView();
            else if (FindScrollViewer(_viewer) is { } sv) sv.ScrollToTop();
        });
    }

    /// <summary>Filters the topic list to topics containing the search text and re-highlights the open topic</summary>
    private void ApplySearch()
    {
        string q = HelpRenderer.RemoveDiacritics(_search.Text.Trim());
        int visible = 0;
        foreach (ListBoxItem item in _nav.Items)
        {
            var t = (HelpTopic)item.Tag;
            bool match = q.Length == 0 || _plain[t.Id].Contains(q, StringComparison.OrdinalIgnoreCase);
            item.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) visible++;
        }
        _searchHint.Text = q.Length == 0 ? "Type to search all topics."
            : visible == 0 ? "Nothing found - try another word."
            : $"Found in {visible} topic{(visible == 1 ? "" : "s")}.";

        if (_current is null) return;
        bool currentMatches = q.Length == 0 || _plain[_current.Id].Contains(q, StringComparison.OrdinalIgnoreCase);
        if (!currentMatches && _nav.Items.Cast<ListBoxItem>().FirstOrDefault(i => i.Visibility == Visibility.Visible) is { Tag: HelpTopic first })
            ShowTopic(first, null);
        else
            ShowTopic(_current, null);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            if (_search.Text.Length > 0 && _search.IsKeyboardFocusWithin) _search.Clear();
            else Close();
            e.Handled = true;
        }
        else if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _search.Focus();
            _search.SelectAll();
            e.Handled = true;
        }
        else if ((key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) || (key == Key.Back && !_search.IsKeyboardFocusWithin))
        {
            GoBack();
            e.Handled = true;
        }
        else if (key == Key.Enter && _search.IsKeyboardFocusWithin)
        {
            _viewer.Focus();
            e.Handled = true;
        }
    }

    private void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ModernDialog.ShowCore(this, "Help", "Could not open the link:\n" + url, null, 0, 0, new[] { "OK" }, -1);
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }
}
