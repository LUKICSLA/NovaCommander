using System.Collections.ObjectModel;
using NovaCommander.Mvvm;

namespace NovaCommander.ViewModels;

/// <summary>Left or right side with its tabs</summary>
public sealed class PanelSide : ObservableObject
{
    private PanelViewModel _current;

    public PanelSide(PanelViewModel first)
    {
        _current = first;
        first.IsCurrentTab = true;
        Tabs.Add(first);
        Tabs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowTabs));
    }

    public ObservableCollection<PanelViewModel> Tabs { get; } = new();
    public bool ShowTabs => Tabs.Count > 1;

    public PanelViewModel Current
    {
        get => _current;
        set
        {
            if (ReferenceEquals(_current, value)) return;
            _current.IsCurrentTab = false;
            _current = value;
            value.IsCurrentTab = true;
            OnPropertyChanged();
        }
    }
}

public sealed record CommandInfo(string Group, string Name, string Glyph, string Gesture, System.Windows.Input.ICommand Command);

public sealed record MenuEntry(string Header, string Glyph = "", Action? Action = null, string Gesture = "")
{
    public static readonly MenuEntry Separator = new("-");
    public bool IsSeparator => Header == "-";
}
