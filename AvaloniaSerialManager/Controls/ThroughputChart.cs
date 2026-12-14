using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Controls;

/// <summary>
/// Lightweight live chart for RX/TX throughput. It is drawn directly with
/// Avalonia primitives so the app does not depend on a third-party chart
/// package, and it scales automatically to the busiest sample in view.
/// </summary>
public sealed class ThroughputChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ThroughputSample>?> SamplesProperty =
        AvaloniaProperty.Register<ThroughputChart, IReadOnlyList<ThroughputSample>?>(nameof(Samples));

    public static readonly StyledProperty<IBrush?> RxBrushProperty =
        AvaloniaProperty.Register<ThroughputChart, IBrush?>(nameof(RxBrush));

    public static readonly StyledProperty<IBrush?> TxBrushProperty =
        AvaloniaProperty.Register<ThroughputChart, IBrush?>(nameof(TxBrush));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<ThroughputChart, IBrush?>(nameof(GridBrush));

    public static readonly StyledProperty<IBrush?> LabelBrushProperty =
        AvaloniaProperty.Register<ThroughputChart, IBrush?>(nameof(LabelBrush));

    private const double LeftPadding = 50;
    private const double TopPadding = 6;
    private const double RightPadding = 10;
    private const double BottomPadding = 18;
    private const int MaxRenderedPoints = 240;

    static ThroughputChart()
    {
        AffectsRender<ThroughputChart>(
            SamplesProperty,
            RxBrushProperty,
            TxBrushProperty,
            GridBrushProperty,
            LabelBrushProperty);
    }

    public IReadOnlyList<ThroughputSample>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public IBrush? RxBrush
    {
        get => GetValue(RxBrushProperty);
        set => SetValue(RxBrushProperty, value);
    }

    public IBrush? TxBrush
    {
        get => GetValue(TxBrushProperty);
        set => SetValue(TxBrushProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public IBrush? LabelBrush
    {
        get => GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 20 || height <= 20)
            return;

        var plot = new Rect(
            LeftPadding,
            TopPadding,
            width - LeftPadding - RightPadding,
            height - TopPadding - BottomPadding);

        if (plot.Width <= 10 || plot.Height <= 10)
            return;

        var samples = Samples;
        if (samples is null || samples.Count == 0)
        {
            DrawCentered(context, "In attesa di traffico…", plot, LabelBrush ?? Brushes.Gray);
            return;
        }

        var labelBrush = LabelBrush ?? Brushes.Gray;
        var gridBrush = GridBrush ?? Brushes.LightGray;
        var rxBrush = RxBrush ?? Brushes.LimeGreen;
        var txBrush = TxBrush ?? Brushes.DeepSkyBlue;

        var stride = Math.Max(1, (int)Math.Ceiling(samples.Count / (double)MaxRenderedPoints));
        var points = new List<ThroughputSample>(samples.Count / stride + 1);
        for (var i = 0; i < samples.Count; i += stride)
            points.Add(samples[i]);

        if (points[^1].Offset != samples[^1].Offset)
            points.Add(samples[^1]);

        var maxRate = points.Max(s => s.MaxRate);
        var scale = NiceCeiling(maxRate);

        // Horizontal grid and byte-rate labels.
        var gridPen = new Pen(gridBrush, 1);
        for (var i = 0; i <= 4; i++)
        {
            var ratio = i / 4.0;
            var y = plot.Bottom - ratio * plot.Height;
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            var text = FormatRate(scale * ratio);
            var formatted = CreateText(text, labelBrush);
            context.DrawText(formatted, new Point(plot.Left - 6 - formatted.Width, y - formatted.Height / 2));
        }

        if (maxRate <= 0)
        {
            DrawCentered(context, "Nessun traffico nel periodo", plot, labelBrush);
            return;
        }

        // Time labels at both ends of the sample window.
        var firstOffset = CreateText(FormatOffset(samples[0].Offset), labelBrush);
        var lastOffset = CreateText(FormatOffset(samples[^1].Offset), labelBrush);
        context.DrawText(firstOffset, new Point(plot.Left, plot.Bottom + 4));
        context.DrawText(lastOffset, new Point(plot.Right - lastOffset.Width, plot.Bottom + 4));

        using (context.PushClip(plot))
        {
            var rxPoints = new List<Point>(points.Count);
            var txPoints = new List<Point>(points.Count);
            var hasTx = false;

            for (var i = 0; i < points.Count; i++)
            {
                var x = points.Count == 1
                    ? plot.Left
                    : plot.Left + i / (points.Count - 1.0) * plot.Width;

                var sample = points[i];
                rxPoints.Add(new Point(x, MapY(sample.RxBytesPerSecond, scale, plot)));
                txPoints.Add(new Point(x, MapY(sample.TxBytesPerSecond, scale, plot)));
                hasTx |= sample.TxBytesPerSecond > 0;
            }

            // Soft area under the RX curve.
            if (TryCreateFill(rxBrush, 52) is { } fill && rxPoints.Count > 1)
                context.DrawGeometry(fill, null, BuildArea(rxPoints, plot.Bottom));

            if (rxPoints.Count == 1)
                context.DrawEllipse(rxBrush, null, rxPoints[0], 2.5, 2.5);
            else
                context.DrawGeometry(null, new Pen(rxBrush, 1.6), BuildLine(rxPoints));

            if (hasTx)
            {
                if (txPoints.Count == 1)
                    context.DrawEllipse(txBrush, null, txPoints[0], 2.5, 2.5);
                else
                    context.DrawGeometry(null, new Pen(txBrush, 1.3), BuildLine(txPoints));
            }
        }
    }

    private static double MapY(double rate, double scale, Rect plot)
        => plot.Bottom - Math.Clamp(rate / scale, 0, 1) * plot.Height;

    private static StreamGeometry BuildLine(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.BeginFigure(points[0], isFilled: false);
        for (var i = 1; i < points.Count; i++)
            ctx.LineTo(points[i]);
        ctx.EndFigure(isClosed: false);
        return geometry;
    }

    private static StreamGeometry BuildArea(IReadOnlyList<Point> points, double baseline)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.BeginFigure(new Point(points[0].X, baseline), isFilled: true);
        foreach (var point in points)
            ctx.LineTo(point);
        ctx.LineTo(new Point(points[^1].X, baseline));
        ctx.EndFigure(isClosed: true);
        return geometry;
    }

    private static void DrawCentered(DrawingContext context, string text, Rect plot, IBrush brush)
    {
        var formatted = CreateText(text, brush);
        context.DrawText(
            formatted,
            new Point(
                plot.Left + (plot.Width - formatted.Width) / 2,
                plot.Top + (plot.Height - formatted.Height) / 2));
    }

    private static FormattedText CreateText(string text, IBrush brush)
        => new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            9.5,
            brush);

    private static IBrush? TryCreateFill(IBrush brush, byte alpha)
        => brush is ISolidColorBrush solid
            ? new SolidColorBrush(Color.FromArgb(alpha, solid.Color.R, solid.Color.G, solid.Color.B))
            : null;

    /// <summary>Rounds up to 1, 2 or 5 times a power of ten, like chart axes do.</summary>
    private static double NiceCeiling(double value)
    {
        if (value <= 0)
            return 1;

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        var normalized = value / magnitude;
        var nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return nice * magnitude;
    }

    private static string FormatRate(double bytesPerSecond) => bytesPerSecond switch
    {
        >= 1024 * 1024 => $"{bytesPerSecond / (1024 * 1024):0.#} MB/s",
        >= 1024 => $"{bytesPerSecond / 1024:0.#} kB/s",
        >= 10 => $"{bytesPerSecond:0} B/s",
        > 0 => $"{bytesPerSecond:0.#} B/s",
        _ => "0"
    };

    private static string FormatOffset(TimeSpan offset)
    {
        var seconds = (int)Math.Round(offset.TotalSeconds);
        return seconds < 60 ? $"{seconds}s" : $"{seconds / 60}m{seconds % 60:00}s";
    }
}
