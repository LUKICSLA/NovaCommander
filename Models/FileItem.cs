using System.Windows.Media;
using NovaCommander.Mvvm;
using NovaCommander.Services;

namespace NovaCommander.Models;

/// <summary>Panel item; immutable data as fields, mutable values notify</summary>
public sealed class FileItem : ObservableObject
{
    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public bool IsParent { get; }
    public DateTime Modified { get; }
    public FileAttributes Attributes { get; }
    public string Extension { get; }
    public string BaseName { get; }

    /// <summary>Item from an archive or server, not a local path</summary>
    public bool IsVirtual { get; init; }

    private string? _displayName;
    /// <summary>Name column text, with relative path in branch view and search</summary>
    public string DisplayName { get => _displayName ?? BaseName; set => _displayName = value; }

    private SvnState _svn;
    /// <summary>SVN state; None = not in a working copy</summary>
    public SvnState Svn
    {
        get => _svn;
        set { if (Set(ref _svn, value)) { OnPropertyChanged(nameof(SvnLetter)); OnPropertyChanged(nameof(SvnTooltip)); } }
    }
    public string SvnLetter => SvnService.Letter(_svn);
    public string SvnTooltip => "Version control: " + SvnService.Describe(_svn);

    private long _size;
    private ImageSource? _icon;
    private bool _isMarked;
    private bool _isCalculating;

    public FileItem(string name, string fullPath, bool isDir, long size, DateTime modified, FileAttributes attrs, bool isParent = false)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDir;
        IsParent = isParent;
        _size = isDir ? -1 : size;
        Modified = modified;
        Attributes = attrs;

        if (isDir || isParent)
        {
            Extension = string.Empty;
            BaseName = name;
        }
        else
        {
            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                Extension = name[(dot + 1)..];
                BaseName = name[..dot];
            }
            else
            {
                Extension = string.Empty;
                BaseName = name;
            }
        }
    }

    public static FileItem Parent(string parentPath) =>
        new("..", parentPath, true, -1, DateTime.MinValue, FileAttributes.Directory, isParent: true);

    public static FileItem Virtual(string name, string fullPath, bool isDir, long size, DateTime modified) =>
        new(name, fullPath, isDir, size, modified, isDir ? FileAttributes.Directory : FileAttributes.Normal) { IsVirtual = true };

    /// <summary>Size in bytes; -1 for folders until calculated</summary>
    public long Size
    {
        get => _size;
        set { if (Set(ref _size, value)) OnPropertyChanged(nameof(SizeText)); }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set { if (Set(ref _icon, value) && _thumbnail is null) OnPropertyChanged(nameof(Preview)); }
    }

    private ImageSource? _thumbnail;
    /// <summary>Large thumbnail for the thumbnails view (loaded on demand)</summary>
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set { if (Set(ref _thumbnail, value)) OnPropertyChanged(nameof(Preview)); }
    }

    /// <summary>Thumbnail if loaded, otherwise the icon</summary>
    public ImageSource? Preview => _thumbnail ?? _icon;
    internal bool ThumbnailRequested;

    /// <summary>Folder of the item (shown in search results)</summary>
    public string Folder => Path.GetDirectoryName(FullPath) ?? "";

    private string? _label;
    /// <summary>Color label (Red, Orange, ...) or null</summary>
    public string? Label { get => _label; set => Set(ref _label, value); }

    private bool _isCursor;
    /// <summary>The item under the cursor (highlighted in the thumbnails view)</summary>
    public bool IsCursor { get => _isCursor; set => Set(ref _isCursor, value); }
    public bool IsMarked { get => _isMarked; set => Set(ref _isMarked, value); }

    public bool IsCalculating
    {
        get => _isCalculating;
        set { if (Set(ref _isCalculating, value)) OnPropertyChanged(nameof(SizeText)); }
    }

    public bool IsHidden => (Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 && !IsParent;

    public string SizeText =>
        IsParent ? string.Empty :
        IsCalculating ? "..." :
        IsDirectory ? (_size >= 0 ? Format.Size(_size) : "<DIR>") :
        Format.Size(_size);

    public string DateText => IsParent ? string.Empty : Format.Date(Modified);

    public string AttrText
    {
        get
        {
            if (IsParent) return string.Empty;
            Span<char> c = stackalloc char[4];
            c[0] = (Attributes & FileAttributes.ReadOnly) != 0 ? 'r' : '-';
            c[1] = (Attributes & FileAttributes.Archive) != 0 ? 'a' : '-';
            c[2] = (Attributes & FileAttributes.Hidden) != 0 ? 'h' : '-';
            c[3] = (Attributes & FileAttributes.System) != 0 ? 's' : '-';
            return new string(c);
        }
    }
}

public sealed class DriveItem
{
    public required string Root { get; init; }
    public required string Letter { get; init; }
    public string Label { get; init; } = "";
    public string Tooltip { get; init; } = "";
    public string Glyph { get; init; } = "";
}
