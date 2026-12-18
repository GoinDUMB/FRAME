using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FRAME.Core;

namespace FRAME.App;

public sealed class MiniMap : Control
{
    private static readonly IBrush Background = Brush.Parse("#131417");
    private static readonly IBrush Overlay = Brush.Parse("#20F1C876");
    private static readonly Pen DarkOutline = new(Brush.Parse("#171717"), 4);
    private static readonly Pen LightOutline = new(Brush.Parse("#FFE09C"), 1.75);
    private ImagePoint? _dragOffset;

    public Bitmap? Bitmap { get; set; }
    public ViewState View { get; set; } = ViewState.Initial;
    public Size PaneSize { get; set; }
    public double DisplayScale { get; set; } = 1;
    public event Action<ImagePoint>? Moved;

    private (double Scale, Rect Image, Rect Region) Geometry()
    {
        if (Bitmap is null || Bounds.Width <= 12 || Bounds.Height <= 12)
            return default;

        double width = Bitmap.PixelSize.Width;
        double height = Bitmap.PixelSize.Height;
        if (View.Angle is 90 or 270)
            (width, height) = (height, width);

        double scale = Math.Min((Bounds.Width - 12) / width, (Bounds.Height - 12) / height);
        var midpoint = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var image = new Rect(midpoint.X - width * scale / 2, midpoint.Y - height * scale / 2, width * scale, height * scale);
        var viewCenter = ViewState.Rotate(View.Center, View.Angle) * scale;
        double factor = DisplayScale * scale / View.Zoom;
        double regionWidth = PaneSize.Width * factor;
        double regionHeight = PaneSize.Height * factor;
        var region = new Rect(midpoint.X + viewCenter.X - regionWidth / 2, midpoint.Y + viewCenter.Y - regionHeight / 2,
            regionWidth, regionHeight);
        return (scale, image, region.Intersect(image));
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background, new Rect(Bounds.Size));
        var (scale, image, region) = Geometry();
        if (Bitmap is null || scale <= 0)
            return;

        using (context.PushTransform(Matrix.CreateRotation(View.Angle * Math.PI / 180) *
                   Matrix.CreateTranslation(image.Center.X, image.Center.Y)))
        {
            double width = Bitmap.PixelSize.Width * scale;
            double height = Bitmap.PixelSize.Height * scale;
            context.DrawImage(Bitmap, new Rect(-width / 2, -height / 2, width, height));
        }
        if (region.Width > 0 && region.Height > 0)
        {
            context.DrawRectangle(Overlay, DarkOutline, region);
            context.DrawRectangle(null, LightOutline, region);
        }
    }

    private ImagePoint MapPoint(Point point, double scale) =>
        ViewState.Rotate(new ImagePoint((point.X - Bounds.Width / 2) / scale,
            (point.Y - Bounds.Height / 2) / scale), -View.Angle);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var (scale, image, region) = Geometry();
        var point = e.GetPosition(this);
        if (scale <= 0 || !image.Contains(point) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var coordinates = MapPoint(point, scale);
        bool onRegion = region.Width > 0 && region.Height > 0 && region.Inflate(2).Contains(point);
        _dragOffset = onRegion ? View.Center - coordinates : new ImagePoint();
        if (!onRegion)
            Moved?.Invoke(coordinates);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var (scale, _, _) = Geometry();
        if (_dragOffset is not { } offset || scale <= 0)
            return;
        Moved?.Invoke(MapPoint(e.GetPosition(this), scale) + offset);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragOffset is null)
            return;
        _dragOffset = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _dragOffset = null;
}
