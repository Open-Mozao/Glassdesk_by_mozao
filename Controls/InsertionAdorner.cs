using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace GlassDesk.Controls;

/// <summary>应用栅格拖拽排序时的插入位置指示线。</summary>
public sealed class InsertionAdorner : Adorner
{
    private static readonly Brush LineBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));
    private static readonly Pen LinePen = CreatePen();

    private double _x;
    private double _y;
    private double _height;

    public InsertionAdorner(UIElement adornedElement) : base(adornedElement)
    {
        IsHitTestVisible = false;
    }

    public void Update(double x, double y, double height)
    {
        _x = x;
        _y = y;
        _height = Math.Max(24, height);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var start = new Point(_x, _y);
        var end = new Point(_x, _y + _height);
        drawingContext.DrawLine(LinePen, start, end);

        // 两端小圆点，避免细线在浅色卡片上看不见
        drawingContext.DrawEllipse(LineBrush, null, start, 3, 3);
        drawingContext.DrawEllipse(LineBrush, null, end, 3, 3);
    }

    private static Pen CreatePen()
    {
        var pen = new Pen(LineBrush, 2);
        pen.Freeze();
        return pen;
    }
}
