using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace NovaCommander.Services;

/// <summary>Velopack updates from GitHub Releases or a URL/folder with releases.win.json</summary>
public sealed class UpdateService
{
    private readonly UpdateManager? _mgr;
    private UpdateInfo? _pending;

    public UpdateService(string? feed)
    {
        Feed = feed?.Trim() ?? "";
        if (Feed.Length == 0) return;
        try
        {
            _mgr = Feed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                ? new UpdateManager(new GithubSource(Feed, null, false, null))
                : new UpdateManager(Feed);
        }
        catch { _mgr = null; }
    }

    public string Feed { get; }

    /// <summary>False when not installed (e.g. run from Visual Studio)</summary>
    public bool IsInstalled => _mgr?.IsInstalled == true;
    public bool IsConfigured => _mgr is not null;

    public string CurrentVersion =>
        (_mgr?.IsInstalled == true ? _mgr.CurrentVersion?.ToString() : null)
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    public string? PendingVersion => _pending?.TargetFullRelease.Version.ToString();

    /// <summary>New version or null</summary>
    public async Task<string?> CheckAsync()
    {
        if (_mgr is null || !_mgr.IsInstalled) return null;
        _pending = await _mgr.CheckForUpdatesAsync().ConfigureAwait(false);
        return PendingVersion;
    }

    public async Task DownloadAsync(Action<int> progress, CancellationToken ct)
    {
        if (_mgr is null || _pending is null) throw new InvalidOperationException("No update is available.");
        await _mgr.DownloadUpdatesAsync(_pending, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Installs the update and restarts</summary>
    public void ApplyAndRestart()
    {
        if (_mgr is null || _pending is null) return;
        _mgr.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }
}
