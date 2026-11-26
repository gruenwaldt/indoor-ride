using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace IndoorRide.Views;

public sealed class CadenceGraph : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>> ValuesProperty =
        AvaloniaProperty.Register<CadenceGraph, IReadOnlyList<double>>(
            nameof(Values), Array.Empty<double>());

    private static readonly Pen GridPen = new(new SolidColorBrush(Color.Parse("#DDE9EA")), 1);
    private static readonly Pen LinePen = new(new SolidColorBrush(Color.Parse("#07839F")), 2);
    private static readonly IBrush PointBrush = new SolidColorBrush(Color.Parse("#FFC928"));

    public IReadOnlyList<double> Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValuesProperty)
        {
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        for (var index = 1; index < 4; index++)
        {
            var y = height * index / 4;
            context.DrawLine(GridPen, new Point(0, y), new Point(width, y));
        }

        if (Values.Count == 0)
        {
            return;
        }

        var maxValue = Math.Max(60, Math.Ceiling(Values.Max() / 20) * 20);
        var points = new Point[Values.Count];
        for (var index = 0; index < Values.Count; index++)
        {
            var x = Values.Count == 1 ? width : width * index / (Values.Count - 1);
            var y = height - Math.Clamp(Values[index] / maxValue, 0, 1) * height;
            points[index] = new Point(x, y);

            if (index > 0)
            {
                context.DrawLine(LinePen, points[index - 1], points[index]);
            }
        }

        context.DrawEllipse(PointBrush, null, points[^1], 3, 3);
    }
}
