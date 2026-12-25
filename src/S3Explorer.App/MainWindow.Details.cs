using Amazon.S3;
using Amazon.S3.Model;
using Avalonia.Controls;
using S3Explorer.Core;

namespace S3Explorer.App;

public sealed record PairRow(string Name, string Value, string ReadOnly = "");

public sealed class PermissionRow
{
    public required string User { get; init; }
    public required S3Grantee Grantee { get; init; }
    public bool FullControl { get; set; }
    public bool Read { get; set; }
    public bool Write { get; set; }
    public bool ReadAcp { get; set; }
    public bool WriteAcp { get; set; }
}

/// <summary>Detail tabs. Showing them only ever reads from the server; changes need Apply.</summary>
public partial class MainWindow
{
    private CancellationTokenSource _details = new();

    private async void QueueDetails()
    {
        _details.Cancel();
        var cts = _details = new CancellationTokenSource();
        try
        {
            ClearDetails();
            ShowUrls();
            if (_session is not { } session || _bucket is not { } bucket || Selected is not [var row]) return;
            _target = (session, bucket, row);
            UpdateCommands();
            await Task.Delay(150, cts.Token); // skip loading while the selection is still moving
            await LoadDetailsAsync(session, bucket, row, cts.Token);
        }
        catch (Exception) when (cts.IsCancellationRequested) { }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound && Selected is [{ IsFolder: true }])
        {
            StatusText.Text = "This folder has no object of its own, so there is nothing to show.";
        }
        catch (Exception e) { Log(S3Session.Describe(e)); }
    }

    private void ClearDetails()
    {
        Permissions.ItemsSource = Headers.ItemsSource = Tags.ItemsSource = Properties.ItemsSource = Versions.ItemsSource = null;
        (_target, _owner, _pairs, _loaded) = (null, null, [], []);
        TotalsButton.IsVisible = false;
        ClearPreview();
        UpdateCommands();
    }

    private async Task LoadDetailsAsync(S3Session session, string bucket, FileRow row, CancellationToken ct)
    {
        var tab = Details.SelectedItem;
        if (tab == PermissionsTab)
        {
            var (owner, grants) = await session.GetAclAsync(bucket, row.Key, ct);
            ct.ThrowIfCancellationRequested();
            ShowPermissions(owner, grants);
        }
        else if (tab == HeadersTab || tab == TagsTab)
        {
            var pairs = tab == HeadersTab ? await session.GetHeadersAsync(bucket, row.Key, ct) : await session.GetTagsAsync(bucket, row.Key, ct);
            ct.ThrowIfCancellationRequested();
            _loaded = pairs.Where(p => tab == TagsTab || S3Session.IsEditableHeader(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            _pairs = pairs.Select(p => new PairRow(p.Key, p.Value, tab == TagsTab || S3Session.IsEditableHeader(p.Key) ? "" : "Yes")).ToList();
            ShowPairs();
        }
        else if (tab == PropertiesTab)
        {
            Properties.ItemsSource = BasicProperties(bucket, row);
            TotalsButton.IsVisible = row.IsFolder;
        }
        else if (tab == VersionsTab)
        {
            var (versions, more) = await session.GetVersionsAsync(bucket, row.Key, ct);
            ct.ThrowIfCancellationRequested();
            Versions.ItemsSource = versions;
            if (more) StatusText.Text = "Showing the first 1,000 versions.";
        }
        else if (tab == PreviewTab && !row.IsFolder) await PreviewAsync(session, bucket, row, ct);
    }

    private static List<PairRow> BasicProperties(string bucket, FileRow row)
    {
        var list = new List<PairRow> { new("Name", row.Name), new("S3 URI", $"s3://{bucket}/{row.Key}") };
        if (!row.IsFolder) list.AddRange([new("Size", $"{row.SizeText} ({row.Size:N0} bytes)"), new("Last modified", $"{row.Modified}"), new("Storage class", row.StorageClass)]);
        return list;
    }

    private async Task CalculateTotalsAsync()
    {
        if (Selected is not [{ IsFolder: true } row]) return;
        var (session, bucket, ct) = (Session, Bucket, _details.Token);
        TotalsButton.IsVisible = false;
        long files = 0, folders = 0, size = 0;
        await foreach (var e in session.ListRecursiveAsync(bucket, row.Key, ct))
        {
            if (e.IsFolder) folders++; else files++;
            size += e.Size;
            if ((files + folders) % 1000 == 0) StatusText.Text = $"Counting: {files + folders:N0} objects";
        }
        ct.ThrowIfCancellationRequested();
        StatusText.Text = "";
        Properties.ItemsSource = BasicProperties(bucket, row).Concat(
            [new("Total files", $"{files:N0}"), new("Folder markers", $"{folders:N0}"), new("Total size", Format.Bytes(size))]).ToList();
    }
}
