using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>The Preview tab: images, tables, formatted JSON and XML, plain text and hex.</summary>
public partial class MainWindow
{
    private const int TextStart = 256 * 1024;
    private int PreviewMax => Math.Clamp(_settings.PreviewLimitMb, 1, 200) * 1024 * 1024;
    private static readonly HashSet<string> ImageTypes = ["png", "jpg", "jpeg", "gif", "bmp", "webp", "ico"];
    private static readonly HashSet<string> TableTypes = ["csv", "tsv"];
    private readonly ComboBox _previewMode = new() { ItemsSource = new[] { "Auto", "Text", "Formatted", "Table", "Image", "Hex" }, SelectedIndex = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _previewWrap = new() { Content = "Wrap lines" };
    private readonly TextBlock _previewInfo = new() { VerticalAlignment = VerticalAlignment.Center };
    private byte[]? _previewData;
    private FileRow? _previewRow;

    private void SetUpPreview()
    {
        Surround(PreviewTab, [new TextBlock { Text = "View as", VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0) }, _previewMode, _previewWrap, _previewInfo],
            [Tool("download", "Load more", LoadMorePreviewAsync, () => _previewRow is { } r && _previewData is { } d && d.Length < Math.Min(r.Size, PreviewMax)), Tool("refresh", "Reload", Reload, () => _previewRow is not null)]);
        _previewMode.SelectionChanged += (_, _) => ShowPreview();
        _previewWrap.IsCheckedChanged += (_, _) => PreviewText.TextWrapping = _previewWrap.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private void ClearPreview(string message = "Select a file to preview")
    {
        (_previewData, _previewRow) = (null, null);
        _previewInfo.Text = "";
        ShowText(message);
    }

    private void ShowText(string text)
    {
        PreviewText.Text = text;
        (PreviewText.IsVisible, PreviewImage.IsVisible, PreviewTable.IsVisible) = (true, false, false);
        PreviewTable.ItemsSource = null;
        var old = PreviewImage.Source as Bitmap;
        PreviewImage.Source = null;
        old?.Dispose();
    }

    private async Task PreviewAsync(S3Session session, string bucket, FileRow row, CancellationToken ct, int limit = TextStart)
    {
        if (ImageTypes.Contains(row.Type))
        {
            if (row.Size > PreviewMax) { ClearPreview($"This image is too large to preview ({row.SizeText})."); return; }
            limit = PreviewMax;
        }
        ShowText("Loading...");
        byte[] data;
        try { data = await session.ReadStartAsync(bucket, row.Key, limit, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested) { ClearPreview("Preview failed: " + S3Session.Describe(e)); return; }
        ct.ThrowIfCancellationRequested();
        (_previewData, _previewRow) = (data, row);
        ShowPreview();
        UpdateCommands();
    }

    private async Task LoadMorePreviewAsync()
    {
        var (session, bucket, row) = Target;
        if (_previewData is { } d) await PreviewAsync(session, bucket, row, _details.Token, (int)Math.Min(PreviewMax, Math.Max(TextStart, d.Length * 4L)));
    }

    private void ShowPreview()
    {
        if (_previewData is not { } data || _previewRow is not { } row) return;
        var partial = data.Length < row.Size;
        _previewInfo.Text = partial ? $"First {Format.Bytes(data.Length)} of {row.SizeText}" : row.SizeText;
        var mode = _previewMode.SelectedItem as string ?? "Auto";
        if (mode == "Auto")
            mode = ImageTypes.Contains(row.Type) ? "Image" : Core.PreviewText.LooksBinary(data) ? "Hex" : TableTypes.Contains(row.Type) ? "Table" : partial ? "Text" : "Formatted";
        switch (mode)
        {
            case "Image":
                try
                {
                    var image = new Bitmap(new MemoryStream(data));
                    ShowText("");
                    PreviewImage.Source = image;
                    (PreviewText.IsVisible, PreviewImage.IsVisible) = (false, true);
                    _previewInfo.Text += $", {image.PixelSize.Width} x {image.PixelSize.Height} pixels";
                }
                catch (Exception) { ShowText("This file could not be shown as an image."); }
                break;
            case "Table": ShowTable(Core.PreviewText.Table(Core.PreviewText.Decode(data))); break;
            case "Hex": ShowText(Core.PreviewText.Hex(data)); break;
            case "Formatted": ShowText(Core.PreviewText.Pretty(Core.PreviewText.Decode(data))); break;
            default: ShowText(Core.PreviewText.Decode(data)); break;
        }
    }

    private void ShowTable(List<List<string>> rows)
    {
        if (rows.Count == 0) { ShowText("This file has no rows."); return; }
        ShowText("");
        var columns = Math.Min(200, rows.Max(r => r.Count));
        foreach (var r in rows) while (r.Count < columns) r.Add("");
        PreviewTable.Columns.Clear();
        for (var i = 0; i < columns; i++)
            PreviewTable.Columns.Add(new DataGridTextColumn { Header = rows[0][i], Binding = new ReflectionBinding($"[{i}]"), CanUserSort = false, MaxWidth = 500 });
        PreviewTable.ItemsSource = rows.Skip(1).ToList();
        (PreviewText.IsVisible, PreviewTable.IsVisible) = (false, true);
        if (rows.Count >= 1000) _previewInfo.Text += ", first 1,000 rows";
    }
}
