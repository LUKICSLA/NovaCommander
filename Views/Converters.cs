using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace NovaCommander.Views;

/// <summary>True if the panel path is on the given drive</summary>
public sealed class PathOnDriveConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 2 && values[0] is string root && values[1] is string path && path.Length > 0)
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Color label name -> brush for the dot next to the name</summary>
public sealed class LabelBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, System.Windows.Media.Brush> Brushes = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string name || name.Length == 0) return null;
        if (Brushes.TryGetValue(name, out var b)) return b;
        string hex = name.ToLowerInvariant() switch
        {
            "red" => "#EF4444", "orange" => "#F97316", "yellow" => "#EAB308", "green" => "#22C55E",
            "blue" => "#3B82F6", "purple" => "#A855F7", _ => "#9CA3AF"
        };
        var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return Brushes[name] = brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class EmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
