using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace S3Explorer.App;

/// <summary>Continues a table's lines below its last row, so an empty table still looks like one.</summary>
internal sealed class GridFill : Control
{
    private static readonly IBrush Line = new SolidColorBrush(Color.Parse("#F0F0F0"));
    private readonly DataGrid _grid;
    private readonly Control _rows;
    private string _drawn = "";

    /// <summary>Applies to every DataGrid of the app, including those of plugins.</summary>
    public static void Register() => TemplatedControl.TemplateAppliedEvent.AddClassHandler<DataGrid>((grid, e) =>
    {
        if (e.NameScope.Find<Control>("PART_RowsPresenter") is not { Parent: Grid panel } rows) return;
        var fill = new GridFill(grid, rows);
        Grid.SetRow(fill, Grid.GetRow(rows));
        Grid.SetColumn(fill, Grid.GetColumn(rows));
        Grid.SetRowSpan(fill, Grid.GetRowSpan(rows));
        Grid.SetColumnSpan(fill, Grid.GetColumnSpan(rows));
        panel.Children.Insert(panel.Children.IndexOf(rows), fill);
    });

    private GridFill(DataGrid grid, Control rows)
    {
        (_grid, _rows, IsHitTestVisible, ClipToBounds) = (grid, rows, false, true);
        grid.LayoutUpdated += (_, _) =>
        {
            var now = $"{Bottom()} {string.Join(' ', Edges())} {Bounds.Size}";
            if (now == _drawn) return;
            _drawn = now;
            InvalidateVisual();
        };
    }

    private double Bottom() => _rows.GetVisualChildren().OfType<DataGridRow>().Where(r => r.IsVisible).Select(r => r.Bounds.Bottom).DefaultIfEmpty(0).Max();

    private IEnumerable<double> Edges()
    {
        // Column headers are already placed for the current scroll position.
        return _grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Where(h => h.IsVisible && h.Content is not null && h.Bounds.Width > 0).Select(h => h.Bounds.Right).Order();
    }

    public override void Render(DrawingContext context)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double Snap(double v) => Math.Round(v * scale) / scale;
        var (pixel, top) = (1 / scale, Bottom());
        var row = _rows.GetVisualChildren().OfType<DataGridRow>().FirstOrDefault(r => r.IsVisible)?.Bounds.Height ?? 0;
        var height = row > 0 ? row : (Math.Round((double.IsNaN(_grid.RowHeight) ? 18.4 : _grid.RowHeight) * scale) + 1) / scale;
        for (var y = top + height; y <= Bounds.Height; y += height) context.FillRectangle(Line, new Rect(0, Snap(y) - pixel, Bounds.Width, pixel));
        foreach (var x in Edges()) context.FillRectangle(Line, new Rect(Snap(x) - pixel, top, pixel, Math.Max(0, Bounds.Height - top)));
    }
}

/// <summary>The dotted line that joins the buckets in the list.</summary>
internal sealed class TreeLine : Control
{
    public bool Last { get; init; }

    public override void Render(DrawingContext context)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var pixel = 1 / scale;
        double Snap(double v) => Math.Round(v * scale) / scale;
        var (x, middle) = (Snap(11), Snap(Bounds.Height / 2));
        for (var y = 0d; y < (Last ? middle : Bounds.Height); y += 2 * pixel) context.FillRectangle(Brushes.Gray, new Rect(x, y, pixel, pixel));
        for (var i = x; i < Bounds.Width; i += 2 * pixel) context.FillRectangle(Brushes.Gray, new Rect(i, middle, pixel, pixel));
    }
}
