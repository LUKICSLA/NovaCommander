using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public partial class FilePanel : UserControl
{
    private const string InternalDragFormat = "NovaCommander.Source";
    private PanelViewModel? _vm;
    private Point _dragStart;
    private FileItem? _dragItem;
    private bool _isDragging;

    public FilePanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PreviewMouseDown += (_, _) => Activate();
        IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is true) Activate(); };
        DragOver += OnDragOver;
        Drop += OnDrop;
    }

    private PanelViewModel? VM => _vm;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.FocusItemRequested -= OnFocusRequested;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = DataContext as PanelViewModel;
        if (_vm is not null)
        {
            _vm.FocusItemRequested += OnFocusRequested;
            _vm.PropertyChanged += OnVmPropertyChanged;
            UpdateHeaders();
            UpdateSvnColumn();
            UpdateViewMode();
        }
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelViewModel.HasVcs)) Dispatcher.BeginInvoke(UpdateSvnColumn);
        else if (e.PropertyName == nameof(PanelViewModel.ThumbnailView)) Dispatcher.BeginInvoke(UpdateViewMode);
        else if (e.PropertyName == nameof(PanelViewModel.IsSearchMode)) Dispatcher.BeginInvoke(UpdateFolderColumn);
        else if (e.PropertyName == nameof(PanelViewModel.Items) && IsThumbMode) Dispatcher.BeginInvoke(RebuildRows);
        else if (e.PropertyName == nameof(PanelViewModel.SelectedItem) && IsThumbMode) Dispatcher.BeginInvoke(ScrollThumbIntoView);
    }

    /// <summary>SVN column only in a working copy; Name fills the rest</summary>
    private void UpdateSvnColumn()
    {
        SvnColumn.Width = _vm?.HasVcs == true ? 40 : 0;
        OnListSizeChanged(this, null!);
    }

    private void Activate()
    {
        if (_vm is not null) _vm.Main.SetActive(_vm);
    }

    // ===================================================================== Focus / cursor
    private void OnFocusRequested(FileItem? item)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (item is null || _vm is null) return;
            if (IsThumbMode)
            {
                ScrollThumbIntoView();
                if (_vm.IsActive && Window.GetWindow(this) is { IsActive: true } && !PathBox.IsKeyboardFocusWithin && !FilterBox.IsKeyboardFocusWithin && !SearchBox.IsKeyboardFocusWithin)
                    Thumbs.Focus();
                return;
            }
            List.ScrollIntoView(item);
            var w = Window.GetWindow(this);
            if (_vm.IsActive && w is { IsActive: true } && !PathBox.IsKeyboardFocusWithin && !FilterBox.IsKeyboardFocusWithin && !SearchBox.IsKeyboardFocusWithin)
                FocusContainer(item);
        });
    }

    private void FocusContainer(object item)
    {
        if (List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c) { c.Focus(); return; }
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c2) c2.Focus();
        else List.Focus();
    }

    public void FocusList()
    {
        if (IsThumbMode)
        {
            if (_vm is { SelectedItem: null } && _vm.Items.Count > 0) _vm.SelectedItem = _vm.Items[0];
            ScrollThumbIntoView();
            Thumbs.Focus();
            return;
        }
        var item = List.SelectedItem ?? (List.Items.Count > 0 ? List.Items[0] : null);
        if (item is null) { List.Focus(); return; }
        if (List.SelectedItem is null) List.SelectedItem = item;
        List.ScrollIntoView(item);
        FocusContainer(item);
    }

    public void FocusPath()
    {
        PathBox.Focus();
        PathBox.SelectAll();
    }

    public void FocusFilter()
    {
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    public void MoveCursor(int delta)
    {
        if (IsThumbMode) { MoveThumb(delta); return; }
        if (List.Items.Count == 0) return;
        int idx = Math.Clamp(List.SelectedIndex + delta, 0, List.Items.Count - 1);
        List.SelectedIndex = idx;
        var item = List.Items[idx];
        List.ScrollIntoView(item);
        FocusContainer(item);
    }

    // ===================================================================== Thumbnails view
    private const double TileWidth = 138;
    private int _columns = 1;
    private bool IsThumbMode => _vm?.ThumbnailView == true;

    private void UpdateViewMode()
    {
        bool thumbs = IsThumbMode;
        Thumbs.Visibility = thumbs ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = thumbs ? Visibility.Collapsed : Visibility.Visible;
        if (thumbs) RebuildRows(); else Thumbs.ItemsSource = null;
        if (IsKeyboardFocusWithin) FocusList();
    }

    private void RebuildRows()
    {
        if (_vm is null || !IsThumbMode) return;
        _columns = Math.Max(1, (int)((Thumbs.ActualWidth - 24) / TileWidth));
        var items = _vm.Items;
        var rows = new List<List<FileItem>>((items.Count + _columns - 1) / _columns);
        for (int i = 0; i < items.Count; i += _columns) rows.Add(items.Skip(i).Take(_columns).ToList());
        Thumbs.ItemsSource = rows;
        ScrollThumbIntoView();
    }

    private void OnThumbsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsThumbMode) return;
        int cols = Math.Max(1, (int)((Thumbs.ActualWidth - 24) / TileWidth));
        if (cols != _columns) RebuildRows();
    }

    private void ScrollThumbIntoView()
    {
        if (_vm?.SelectedItem is not { } sel || Thumbs.ItemsSource is not List<List<FileItem>> rows) return;
        int idx = IndexOf(sel);
        if (idx >= 0 && idx / _columns < rows.Count) Thumbs.ScrollIntoView(rows[idx / _columns]);
    }

    private int IndexOf(FileItem item)
    {
        var items = _vm!.Items;
        for (int i = 0; i < items.Count; i++) if (ReferenceEquals(items[i], item)) return i;
        return -1;
    }

    private void MoveThumb(int delta)
    {
        if (_vm is null || _vm.Items.Count == 0) return;
        int idx = _vm.SelectedItem is null ? 0 : IndexOf(_vm.SelectedItem);
        _vm.SelectedItem = _vm.Items[Math.Clamp(idx + delta, 0, _vm.Items.Count - 1)];
    }

    private void OnThumbKey(object sender, KeyEventArgs e)
    {
        if (_vm is null || Keyboard.Modifiers != ModifierKeys.None) return;
        int page = Math.Max(1, (int)(Thumbs.ActualHeight / 156)) * _columns;
        int? delta = e.Key switch
        {
            Key.Left => -1,
            Key.Right => 1,
            Key.Up => -_columns,
            Key.Down => _columns,
            Key.PageUp => -page,
            Key.PageDown => page,
            Key.Home => -_vm.Items.Count,
            Key.End => _vm.Items.Count,
            _ => null
        };
        if (delta is null) return;
        MoveThumb(delta.Value);
        e.Handled = true;
    }

    private void OnTileLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FileItem item } && _vm is { IsLocal: true }) ThumbnailLoader.Request(item);
    }

    private void OnTileMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { DataContext: FileItem item }) return;
        Activate();
        if (e.ClickCount == 2) { _vm.Open(item); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && !item.IsParent) item.IsMarked = !item.IsMarked;
        _vm.SelectedItem = item;
        Thumbs.Focus();
        e.Handled = true;
    }

    // ===================================================================== Path / filter
    private async void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key != Key.Tab) _pathCompletions = null;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await _vm.NavigateAsync(_vm.PathInput);
            FocusList();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _vm.PathInput = _vm.CurrentPath;
            FocusList();
        }
    }

    // ===================================================================== Search mode
    private void UpdateFolderColumn()
    {
        FolderColumn.Width = _vm?.IsSearchMode == true ? 280 : 0;
        OnListSizeChanged(this, null!);
    }

    public void FocusSearch()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { SearchBox.Focus(); SearchBox.SelectAll(); });
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                _vm.EndSearch();
                FocusList();
                break;
            case Key.Down or Key.Enter or Key.PageDown:
                e.Handled = true;
                if (_vm.Items.Count > 1 && (_vm.SelectedItem is null || _vm.SelectedItem.IsParent)) _vm.SelectedItem = _vm.Items[1];
                FocusList();
                break;
        }
    }

    private void OnEndSearch(object sender, RoutedEventArgs e)
    {
        _vm?.EndSearch();
        FocusList();
    }

    // ===================================================================== Tab completion in the path box
    private List<string>? _pathCompletions;
    private int _pathIndex;

    public void CompletePath(bool back)
    {
        if (_vm is null) return;
        if (_pathCompletions is null)
        {
            _pathCompletions = PathCompletion.Complete(PathBox.Text, _vm.IsVirtualList ? "" : _vm.CurrentPath, foldersOnly: true);
            _pathIndex = back ? _pathCompletions.Count : -1;
        }
        if (_pathCompletions.Count == 0) return;
        _pathIndex = (_pathIndex + (back ? -1 : 1) + _pathCompletions.Count) % _pathCompletions.Count;
        var list = _pathCompletions;
        _vm.PathInput = list[_pathIndex];
        _pathCompletions = list; // setting the text must not reset the cycle
        PathBox.CaretIndex = PathBox.Text.Length;
    }

    private void OnPathFocus(object sender, KeyboardFocusChangedEventArgs e)
        => Dispatcher.BeginInvoke(DispatcherPriority.Input, PathBox.SelectAll);

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _vm.Filter = "";
            FocusList();
        }
        else if (e.Key is Key.Enter or Key.Down)
        {
            e.Handled = true;
            FocusList();
        }
    }

    // ===================================================================== Sorting and columns
    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (e.OriginalSource is GridViewColumnHeader { Tag: string tag } && Enum.TryParse<SortColumn>(tag, out var col))
        {
            _vm.Sort(col);
            UpdateHeaders();
        }
    }

    private void UpdateHeaders()
    {
        if (_vm is null) return;
        string A(SortColumn c) => _vm.SortColumn == c ? (_vm.SortAscending ? "  ↑" : "  ↓") : "";
        HName.Content = "Name" + A(SortColumn.Name);
        HExt.Content = "Type" + A(SortColumn.Extension);
        HSize.Content = "Size" + A(SortColumn.Size);
        HDate.Content = "Modified" + A(SortColumn.Date);
    }

    /// <summary>Name column fills the remaining width</summary>
    private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (List.View is not GridView gv) return;
        double others = gv.Columns.Where(c => c != NameColumn).Sum(c => c.ActualWidth);
        NameColumn.Width = Math.Max(140, List.ActualWidth - others - 34);
    }

    // ===================================================================== Mouse
    private FileItem? ItemFromSource(object source)
    {
        if (source is not DependencyObject d || (d is not Visual && d is not System.Windows.Media.Media3D.Visual3D)) return null;
        return (ItemsControl.ContainerFromElement(List, d) as ListViewItem)?.DataContext as FileItem;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || e.ChangedButton != MouseButton.Left) return;
        var item = ItemFromSource(e.OriginalSource);
        if (item is not null) _vm.Open(item);
    }

    private void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null) return;
        var item = ItemFromSource(e.OriginalSource);
        _dragItem = item is { IsParent: false } ? item : null;
        _dragStart = e.GetPosition(List);
        if (item is null) return;

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            _vm.ToggleMark(item);
            e.Handled = true;
            List.Focus();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            int from = List.SelectedIndex;
            int to = List.Items.IndexOf(item);
            _vm.MarkRange(from, to);
            List.SelectedItem = item;
            FocusContainer(item);
            e.Handled = true;
        }
    }

    // ===================================================================== Drag & drop
    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (_vm is null || _dragItem is null || _isDragging || e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(List);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var items = _dragItem.IsMarked ? _vm.GetTargets() : new List<FileItem> { _dragItem };
        var data = new DataObject(DataFormats.FileDrop, items.Select(i => i.FullPath).ToArray());
        data.SetData(InternalDragFormat, _vm.CurrentPath);
        _isDragging = true;
        try { DragDrop.DoDragDrop(List, data, DragDropEffects.Copy | DragDropEffects.Move); }
        finally
        {
            _isDragging = false;
            _dragItem = null;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || _isDragging) e.Effects = DragDropEffects.None;
        else e.Effects = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_vm is null || _isDragging) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        // drop on a folder = into it, otherwise into the current folder
        string dest = _vm.CurrentPath;
        if (ItemFromSource(e.OriginalSource) is { IsDirectory: true, IsParent: false } target) dest = target.FullPath;

        var list = paths.Where(p => !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)),
            Path.TrimEndingDirectorySeparator(dest), StringComparison.OrdinalIgnoreCase)).ToList();
        if (list.Count == 0) return;

        bool move = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        Activate();
        _ = _vm.Main.DropAsync(list, dest, move);
        e.Handled = true;
    }
}
