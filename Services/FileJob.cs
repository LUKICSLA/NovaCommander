using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Windows.Input;
using NovaCommander.Mvvm;

namespace NovaCommander.Services;

public enum JobKind { Copy, Move, Delete }

/// <summary>Operation state; workers update counters atomically, the UI polls them ~7 times per second</summary>
public sealed class FileJob : ObservableObject
{
    public FileJob(JobKind kind, string title)
    {
        Kind = kind;
        Title = title;
        CancelCommand = new RelayCommand(() => { Cts.Cancel(); Resume(); });
        PauseCommand = new RelayCommand(() => { if (IsPaused) Resume(); else Pause(); });
        _sw.Start();
    }

    public JobKind Kind { get; }
    public string Title { get; }
    public CancellationTokenSource Cts { get; } = new();
    public ICommand CancelCommand { get; }
    public ICommand PauseCommand { get; }
    public ConcurrentQueue<string> Errors { get; } = new();

    // ---- written by worker threads ----
    internal long BytesDone;
    internal long TotalBytes;
    internal long FilesDone;
    internal long TotalFiles;
    internal volatile string Phase = "Preparing...";
    /// <summary>RAM copy of a large file: bytes read and not yet written / buffer size (0 = not used)</summary>
    internal long RamBuffered;
    internal long RamCapacity;
    internal volatile string RamMode = "";

    private readonly Stopwatch _sw = new();
    private long _lastBytes;
    private double _lastTime;
    private double _speed;

    private double _progress;
    private string _status = "Preparing...";
    private string _detail = "";
    private bool _isDone;
    private bool _isIndeterminate = true;

    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public bool IsDone { get => _isDone; private set => Set(ref _isDone, value); }
    public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }
    public bool HasErrors => !Errors.IsEmpty;
    public TimeSpan Elapsed => _sw.Elapsed;

    public void AddError(string msg) => Errors.Enqueue(msg);

    // ---- pause / resume
    private TaskCompletionSource? _resume; // set while paused
    private bool _isPaused;

    public bool IsPaused { get => _isPaused; private set => Set(ref _isPaused, value); }

    public void Pause()
    {
        if (IsDone || Volatile.Read(ref _resume) is not null) return;
        _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsPaused = true;
        Status = "Paused";
    }

    public void Resume()
    {
        var t = Interlocked.Exchange(ref _resume, null);
        t?.TrySetResult();
        IsPaused = false;
    }

    /// <summary>Waits while paused (worker threads, async)</summary>
    public Task PausePointAsync(CancellationToken ct) => Volatile.Read(ref _resume) is { } t ? t.Task.WaitAsync(ct) : Task.CompletedTask;

    /// <summary>Waits while paused (blocking, e.g. inside the CopyFileEx callback)</summary>
    public void PausePoint(CancellationToken ct) { if (Volatile.Read(ref _resume) is { } t) t.Task.Wait(ct); }

    /// <summary>Called by the UI timer</summary>
    public void Tick()
    {
        if (IsDone) return;
        if (IsPaused)
        {
            // restart speed measurement after resume
            _lastTime = _sw.Elapsed.TotalSeconds;
            _lastBytes = Interlocked.Read(ref BytesDone);
            Status = "Paused";
            Detail = "";
            return;
        }
        long done = Interlocked.Read(ref BytesDone);
        long total = Interlocked.Read(ref TotalBytes);
        long files = Interlocked.Read(ref FilesDone);
        long totalFiles = Interlocked.Read(ref TotalFiles);

        double now = _sw.Elapsed.TotalSeconds;
        double dt = now - _lastTime;
        if (dt > 0.25)
        {
            double inst = (done - _lastBytes) / dt;
            _speed = _speed <= 0 ? inst : _speed * 0.7 + inst * 0.3; // smoothing
            _lastBytes = done;
            _lastTime = now;
        }

        if (Kind == JobKind.Delete)
        {
            IsIndeterminate = totalFiles == 0;
            Progress = totalFiles > 0 ? files * 100.0 / totalFiles : 0;
            Status = totalFiles > 0 ? $"{Format.Number(files)} / {Format.Number(totalFiles)}" : Phase;
            Detail = "";
            return;
        }

        IsIndeterminate = total == 0 && totalFiles == 0;
        Progress = total > 0 ? Math.Min(100, done * 100.0 / total) : totalFiles > 0 ? files * 100.0 / totalFiles : 0;
        Status = totalFiles > 0
            ? $"{Format.Size(done)} / {Format.Size(total)}  •  {Format.Number(files)} / {Format.Number(totalFiles)} files"
            : Phase;

        string eta = _speed > 1 && total > done ? Format.Eta(TimeSpan.FromSeconds((total - done) / _speed)) : "";
        Detail = _speed > 1 ? $"{Format.Speed(_speed)}{(eta.Length > 0 ? "  •  " + eta + " left" : "")}" : "";
        long cap = Interlocked.Read(ref RamCapacity);
        if (cap > 0)
        {
            string ram = $"RAM {Format.Size(Math.Max(0, Interlocked.Read(ref RamBuffered)))}/{Format.Size(cap)}";
            Detail = Detail.Length > 0 ? Detail + "  •  " + ram : ram;
        }
    }

    public void Complete(bool cancelled)
    {
        IsIndeterminate = false;
        Progress = 100;
        Resume();
        _sw.Stop();
        string time = _sw.Elapsed.TotalSeconds < 1 ? "" : $" in {Format.Eta(_sw.Elapsed)}";
        Status = cancelled ? "Cancelled" :
                 HasErrors ? $"Finished with errors ({Errors.Count})" :
                 $"Done{time}";
        long total = Interlocked.Read(ref TotalBytes);
        Detail = !cancelled && total > 0 && _sw.Elapsed.TotalSeconds > 0.5
            ? "average " + Format.Speed(total / _sw.Elapsed.TotalSeconds) : "";
        IsDone = true;
        OnPropertyChanged(nameof(HasErrors));
        if (Interlocked.Exchange(ref _logged, 1) == 0) WriteLog(cancelled);
    }

    private int _logged;

    /// <summary>One history line per operation, failed items below it</summary>
    private void WriteLog(bool cancelled)
    {
        var sb = new StringBuilder();
        sb.Append(Title).Append(" | ").Append(Status);
        long files = Interlocked.Read(ref FilesDone), totalFiles = Interlocked.Read(ref TotalFiles);
        long total = Interlocked.Read(ref TotalBytes);
        if (totalFiles > 0) sb.Append($" | {Format.Number(files)}/{Format.Number(totalFiles)} files");
        if (total > 0) sb.Append($" | {Format.Size(total)} processed");
        sb.Append($" | {Format.Eta(_sw.Elapsed)}");
        if (Detail.Length > 0) sb.Append(" | ").Append(Detail);
        const int max = 100;
        foreach (var err in Errors.Take(max)) sb.Append("\n! ").Append(err);
        if (Errors.Count > max) sb.Append($"\n! ... and {Errors.Count - max} more");
        if (HasErrors || cancelled) Log.Warn(Kind.ToString(), sb.ToString());
        else Log.Info(Kind.ToString(), sb.ToString());
    }
}
