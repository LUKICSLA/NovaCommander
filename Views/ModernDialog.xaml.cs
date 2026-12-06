using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NovaCommander.Views;

public partial class ModernDialog : Window
{
    private int _result = -1;
    private int _defaultIndex;
    private int _cancelIndex;

    private ModernDialog()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public static (int Index, string? Text) Show(Window? owner, string title, string message, string? input,
        int defaultIndex, int cancelIndex, params string[] buttons)
        => ShowCore(owner, title, message, input, defaultIndex, cancelIndex, buttons, -1);

    public static (int Index, string? Text) ShowCore(Window? owner, string title, string message, string? input,
        int defaultIndex, int cancelIndex, string[] buttons, int selectLength)
    {
        var r = ShowFull(owner, title, message, input, null, 0, null, false, defaultIndex, cancelIndex, buttons, selectLength);
        return (r.Index, r.Text);
    }

    /// <summary>Full version: optional text box, choice list and check box</summary>
    public static (int Index, string? Text, int Choice, bool Check) ShowFull(Window? owner, string title, string message,
        string? input, string[]? choices, int choice, string? checkText, bool check,
        int defaultIndex, int cancelIndex, string[] buttons, int selectLength)
    {
        var d = new ModernDialog { _defaultIndex = defaultIndex, _cancelIndex = cancelIndex, _result = cancelIndex };
        if (owner is { IsVisible: true }) d.Owner = owner;
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        d.TitleText.Text = title;
        d.MessageText.Text = message;
        d.MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        if (buttons.Length > 4) d.Width = 660;

        for (int i = 0; i < buttons.Length; i++)
        {
            int idx = i;
            var b = new Button { Content = buttons[i], Margin = new Thickness(6, 4, 0, 0), MinWidth = 96 };
            if (i == defaultIndex) b.Style = (Style)d.FindResource("AccentButton");
            b.Click += (_, _) => { d._result = idx; d.DialogResult = true; };
            d.ButtonsPanel.Children.Add(b);
        }

        if (choices is { Length: > 0 })
        {
            d.ChoiceBox.Visibility = Visibility.Visible;
            foreach (var c in choices) d.ChoiceBox.Items.Add(c);
            d.ChoiceBox.SelectedIndex = Math.Clamp(choice, 0, choices.Length - 1);
        }
        if (checkText is not null)
        {
            d.OptionCheck.Visibility = Visibility.Visible;
            d.OptionCheck.Content = checkText;
            d.OptionCheck.IsChecked = check;
        }

        if (input is not null)
        {
            d.InputBox.Visibility = Visibility.Visible;
            d.InputBox.Text = input;
            d.Loaded += (_, _) =>
            {
                d.InputBox.Focus();
                if (selectLength >= 0) d.InputBox.Select(0, Math.Min(selectLength, input.Length));
                else d.InputBox.SelectAll();
            };
        }
        else if (choices is { Length: > 0 })
        {
            d.Loaded += (_, _) => d.ChoiceBox.Focus();
        }
        else if (d.ButtonsPanel.Children.Count > defaultIndex && defaultIndex >= 0)
        {
            d.Loaded += (_, _) => ((Button)d.ButtonsPanel.Children[defaultIndex]).Focus();
        }

        d.ShowDialog();
        return (d._result, input is null ? null : d.InputBox.Text, d.ChoiceBox.SelectedIndex, d.OptionCheck.IsChecked == true);
    }

    /// <summary>Sign-in: user name, password, remember</summary>
    public static (string User, string Password, bool Save)? ShowLogin(Window? owner, string title, string message, string user)
    {
        var d = new ModernDialog { _defaultIndex = 0, _cancelIndex = 1, _result = 1 };
        if (owner is { IsVisible: true }) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        d.TitleText.Text = title;
        d.MessageText.Text = message;
        d.InputBox.Visibility = Visibility.Visible;
        d.InputBox.Text = user;
        d.PasswordInput.Visibility = Visibility.Visible;
        d.OptionCheck.Visibility = Visibility.Visible;
        d.OptionCheck.Content = "Remember (SVN stores it encrypted for your account)";
        d.OptionCheck.IsChecked = true;
        foreach (var (text, idx) in new[] { ("Sign in", 0), ("Cancel", 1) })
        {
            var b = new Button { Content = text, Margin = new Thickness(6, 4, 0, 0), MinWidth = 96 };
            if (idx == 0) b.Style = (Style)d.FindResource("AccentButton");
            b.Click += (_, _) => { d._result = idx; d.DialogResult = true; };
            d.ButtonsPanel.Children.Add(b);
        }
        d.Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(user)) d.InputBox.Focus(); else d.PasswordInput.Focus();
        };
        d.ShowDialog();
        return d._result == 0 ? (d.InputBox.Text.Trim(), d.PasswordInput.Password, d.OptionCheck.IsChecked == true) : null;
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _result = _defaultIndex;
            DialogResult = true;
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _result = _cancelIndex;
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox) DragMove();
    }
}
