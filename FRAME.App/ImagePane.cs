using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FRAME.Core;

namespace FRAME.App;

internal sealed class ImagePane : Control
{
    private static readonly IBrush Background = Brush.Parse("#111216");
    private Point? _lastPointer;

    public required Bitmap Bitmap { get; init; }
    public ViewState View { get; set; } = ViewState.Initial;
    public event Action? Activated;
    public event Action<ImagePoint>? Panned;
    public event Action<ImagePoint, double>? Zoomed;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background, bounds);
        double scale = View.Zoom / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        var center = ViewState.Rotate(View.Center, View.Angle) * scale;
        var transform = Matrix.CreateRotation(View.Angle * Math.PI / 180)
            * Matrix.CreateTranslation(bounds.Width / 2 - center.X, bounds.Height / 2 - center.Y);
        using var clip = context.PushClip(bounds);
        using var rendering = context.PushRenderOptions(new RenderOptions
        {
            BitmapInterpolationMode = View.Zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality
        });
        using var position = context.PushTransform(transform);
        var pixels = Bitmap.PixelSize;
        context.DrawImage(Bitmap, new Rect(-pixels.Width * scale / 2, -pixels.Height * scale / 2,
            pixels.Width * scale, pixels.Height * scale));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var point = e.GetPosition(this);
        Zoomed?.Invoke(new ImagePoint(point.X - Bounds.Width / 2, point.Y - Bounds.Height / 2), Math.Pow(1.2, e.Delta.Y));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Activated?.Invoke();
        _lastPointer = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_lastPointer is not { } last)
            return;
        var point = e.GetPosition(this);
        _lastPointer = point;
        Panned?.Invoke(new ImagePoint(point.X - last.X, point.Y - last.Y));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_lastPointer is null)
            return;
        _lastPointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _lastPointer = null;
}
