using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MaxaBackup.App;

/// <summary>
/// A dial from 0 to 100 % with a needle (0.5.0): processor, memory, how full a disk is.
/// Green, orange from <see cref="WarnAt"/>, red from <see cref="AlarmAt"/>; grey "—" when the value is not known.
/// </summary>
public sealed class Gauge : FrameworkElement
{
    private const double StartAngle = 135, Sweep = 270;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double?), typeof(Gauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((Gauge)d).ValueChanged()));

    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(Gauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Percent, or null when it is not known.</summary>
    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public double WarnAt { get; set; } = 75;
    public double AlarmAt { get; set; } = 90;

    /// <summary>The needle moves smoothly to the new value.</summary>
    private void ValueChanged() =>
        BeginAnimation(ShownProperty, new DoubleAnimation(Math.Clamp(Value ?? 0, 0, 100), TimeSpan.FromMilliseconds(400)) { EasingFunction = new QuadraticEase() });

    private static readonly Brush Track = Frozen("#E1E6EB"), Text = Frozen("#333333"), Muted = Frozen("#9AA3AB"),
        Good = Frozen("#3C9D5B"), Warn = Frozen("#E08A1E"), Alarm = Frozen("#C8382F");

    private static Brush Frozen(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 20) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var thickness = size * 0.09;
        var radius = size / 2 - thickness / 2 - 1;
        var shown = (double)GetValue(ShownProperty);
        var known = Value is not null;
        var brush = !known ? Muted : shown >= AlarmAt ? Alarm : shown >= WarnAt ? Warn : Good;

        Arc(dc, center, radius, thickness, Track, 100);
        if (known && shown > 0.3) Arc(dc, center, radius, thickness, brush, shown);

        for (var i = 0; i <= 10; i++)
        {
            var outer = radius - thickness / 2 - 2;
            var inner = outer - size * (i % 5 == 0 ? 0.06 : 0.035);
            dc.DrawLine(new Pen(Muted, i % 5 == 0 ? 1.5 : 1), At(center, inner, i * 10), At(center, outer, i * 10));
        }
        if (known)
        {
            var pen = new Pen(Text, Math.Max(1.5, size * 0.02)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(pen, center, At(center, radius * 0.72, shown));
        }
        dc.DrawEllipse(known ? Text : Muted, null, center, size * 0.04, size * 0.04);

        var label = new FormattedText(known ? $"{Value!.Value:0} %" : "—", Loc.I.Culture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size * 0.16,
            known ? Text : Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        // In the opening at the bottom of the dial, where the needle never goes.
        dc.DrawText(label, new Point(center.X - label.Width / 2, center.Y + radius * 0.98 - label.Height));
    }

    private static Point At(Point center, double radius, double percent)
    {
        var a = (StartAngle + Sweep * percent / 100) * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
    }

    private static void Arc(DrawingContext dc, Point center, double radius, double thickness, Brush brush, double percent)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(At(center, radius, 0), false, false);
            c.ArcTo(At(center, radius, percent), new Size(radius, radius), 0, Sweep * percent / 100 > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
    }
}
