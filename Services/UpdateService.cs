using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace NovaCommander.Services;

/// <summary>
/// Velopack updates from GitHub Releases or a URL/folder with releases.{channel}.json.
/// Channels: stable = regular releases (Velopack channel "win"), nightly = automatic nightly builds
/// (Velopack channel "nightly", published as GitHub pre-releases).
/// </summary>
public sealed class UpdateService
{
    public const string Stable = "stable";
    public const string Nightly = "nightly";
    /// <summary>Velopack's default channel on Windows - the one stable releases are packed into</summary>
    private const string StableVelopackChannel = "win";

    private readonly UpdateManager? _mgr;
    private UpdateInfo? _pending;

    public UpdateService(string? feed, string? channel = Stable)
    {
        Feed = feed?.Trim() ?? "";
        Channel = string.Equals(channel, Nightly, StringComparison.OrdinalIgnoreCase) ? Nightly : Stable;
        if (Feed.Length == 0) return;
        bool nightly = Channel == Nightly;
        var options = new UpdateOptions
        {
            // always explicit, so a copy installed from one channel can switch to the other
            ExplicitChannel = nightly ? Nightly : StableVelopackChannel,
            // back from nightly to stable: the newest stable version is usually lower than the nightly one
            AllowVersionDowngrade = !nightly
        };
        try
        {
            _mgr = Feed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                ? new UpdateManager(new GithubSource(Feed, null, prerelease: nightly), options)
                : new UpdateManager(Feed, options);
        }
        catch { _mgr = null; }
    }

    public string Feed { get; }
    public string Channel { get; }

    /// <summary>False when not installed (e.g. run from Visual Studio)</summary>
    public bool IsInstalled => _mgr?.IsInstalled == true;
    public bool IsConfigured => _mgr is not null;

    public string CurrentVersion =>
        (_mgr?.IsInstalled == true ? _mgr.CurrentVersion?.ToString() : null)
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    public string? PendingVersion => _pending?.TargetFullRelease.Version.ToString();

    /// <summary>The found version is older than the installed one (switching from nightly back to stable)</summary>
    public bool PendingIsDowngrade => _pending?.IsDowngrade == true;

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
        ReleaseNotes.SavePending(_pending); // shown by MainWindow after the restart into the new version
    }

    /// <summary>Installs the update and restarts</summary>
    public void ApplyAndRestart()
    {
        if (_mgr is null || _pending is null) return;
        _mgr.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }
}
