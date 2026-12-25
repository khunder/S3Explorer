using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;

namespace S3Explorer.Core;

public enum TransferKind { Upload, Download, Other }
public enum TransferState { Queued, Running, Stopped, Failed, Completed }

public sealed partial class TransferItem(string title, long size, Func<IProgress<long>, CancellationToken, Task> work) : ObservableObject
{
    public string Title { get; } = title;
    public long Size { get; } = size;
    public string SizeText => Format.Bytes(Size);
    public TransferKind Kind { get; init; } = TransferKind.Other;
    public Action? Completed { get; init; }
    internal Func<IProgress<long>, CancellationToken, Task> Work { get; } = work;
    internal CancellationTokenSource? Cancellation { get; set; }

    [ObservableProperty] private TransferState _state;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _status = "Queued";
    [ObservableProperty] private string _speed = "";
}

/// <summary>Runs a few transfers at a time. Call it from the UI thread only.</summary>
public sealed class TransferManager
{
    private readonly Dictionary<TransferKind, int> _running = Enum.GetValues<TransferKind>().ToDictionary(k => k, _ => 0);
    public Settings Settings { get; set; } = new();
    public ObservableCollection<TransferItem> Items { get; } = [];
    public event Action<TransferItem>? Changed;

    public void Add(IEnumerable<TransferItem> items)
    {
        foreach (var i in items) Items.Add(i);
        Pump();
    }

    /// <summary>Stopped and failed transfers start again from the beginning.</summary>
    public void Start(TransferItem item)
    {
        if (item.State is not (TransferState.Stopped or TransferState.Failed)) return;
        Set(item, TransferState.Queued, "Queued");
        Pump();
    }

    public void Stop(TransferItem item)
    {
        if (item.State == TransferState.Queued) Set(item, TransferState.Stopped, "Stopped");
        else if (item.State == TransferState.Running) item.Cancellation?.Cancel();
    }

    /// <summary>Stops a transfer and removes it from the list.</summary>
    public void Cancel(TransferItem item)
    {
        Stop(item);
        Items.Remove(item);
    }

    private void Pump()
    {
        while (Items.FirstOrDefault(i => i.State == TransferState.Queued && i.Cancellation is null && _running[i.Kind] < Limit(i.Kind)) is { } next)
            _ = RunAsync(next);
    }

    private int Limit(TransferKind kind) =>
        Math.Clamp(kind switch { TransferKind.Upload => Settings.MaxUploads, TransferKind.Download => Settings.MaxDownloads, _ => Settings.MaxOther }, 1, 32);

    /// <summary>Repeats network and server errors. Refusals such as "access denied" would only fail again.</summary>
    private async Task WorkAsync(TransferItem item, IProgress<long> progress, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { await Task.Run(() => item.Work(progress, ct)); return; }
            catch (Exception e) when (attempt < Settings.Retries && !ct.IsCancellationRequested
                && e is HttpRequestException or IOException or Amazon.Runtime.AmazonServiceException { StatusCode: 0 or System.Net.HttpStatusCode.TooManyRequests or >= System.Net.HttpStatusCode.InternalServerError and not System.Net.HttpStatusCode.NotImplemented })
            {
                item.Status = $"Retrying ({attempt + 1} of {Settings.Retries}): {S3Session.Describe(e)}";
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(Settings.RetryDelaySeconds, 0, 3600)), ct);
            }
        }
    }

    private async Task RunAsync(TransferItem item)
    {
        _running[item.Kind]++;
        using var cts = item.Cancellation = new CancellationTokenSource();
        item.Percent = 0;
        Set(item, TransferState.Running, "Running");
        var watch = Stopwatch.StartNew();
        var ui = new Progress<long>(done =>
        {
            if (item.State != TransferState.Running) return;
            item.Percent = item.Size == 0 ? 0 : Math.Min(100, 100.0 * done / item.Size);
            item.Speed = Format.Bytes((long)(done / Math.Max(0.1, watch.Elapsed.TotalSeconds))) + "/s";
        });
        try
        {
            await WorkAsync(item, new Throttled(ui), cts.Token);
            item.Percent = 100;
            Set(item, TransferState.Completed, "Completed");
            item.Completed?.Invoke();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { Set(item, TransferState.Stopped, "Stopped"); }
        catch (Exception e) { Set(item, TransferState.Failed, S3Session.Describe(e)); }
        finally
        {
            item.Speed = "";
            item.Cancellation = null;
            _running[item.Kind]--;
            Pump();
        }
    }

    private void Set(TransferItem item, TransferState state, string status)
    {
        item.State = state;
        item.Status = status;
        Changed?.Invoke(item);
    }

    private sealed class Throttled(IProgress<long> inner) : IProgress<long>
    {
        private long _last;
        public void Report(long value)
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _last) < 100) return;
            Interlocked.Exchange(ref _last, now);
            inner.Report(value);
        }
    }
}

public static class Format
{
    public static string Bytes(long n)
    {
        if (n < 1024) return $"{n} bytes";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        var v = n / 1024.0;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.##} {units[i]}";
    }
}
