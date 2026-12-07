using System.Windows.Input;
using NovaCommander.Services;

namespace NovaCommander.Views;

/// <summary>Turns a key press into the shortcut text used in menus and settings</summary>
public static class KeyGestureText
{
    public static string? From(Key key, ModifierKeys mods)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.System or Key.None or Key.ImeProcessed or Key.DeadCharProcessed) return null;
        string name = key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (int)(key - Key.NumPad0),
            >= Key.F1 and <= Key.F24 => key.ToString(),
            Key.Add => "Num +",
            Key.Subtract => "Num -",
            Key.Multiply => "Num *",
            Key.Divide => "Num /",
            Key.Enter => "Enter",
            Key.Space => "Space",
            Key.Back => "Backspace",
            Key.Delete => "Del",
            Key.Insert => "Ins",
            Key.Escape => "Esc",
            Key.Tab => "Tab",
            Key.PageUp => "PgUp",
            Key.PageDown => "PgDn",
            Key.Oem3 => "`",
            Key.OemPlus => "=",
            Key.OemMinus => "-",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.Oem2 => "/",
            Key.Oem5 => "\\",
            Key.Oem1 => ";",
            Key.Oem7 => "'",
            Key.OemOpenBrackets => "[",
            Key.Oem6 => "]",
            _ => key.ToString()
        };
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(name);
        return KeyMap.Normalize(string.Join("+", parts));
    }

    public static string? From(KeyEventArgs e) => From(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
}
