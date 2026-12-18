namespace FRAME.Core;

public readonly record struct ImagePoint(double X, double Y)
{
    public static ImagePoint operator +(ImagePoint a, ImagePoint b) => new(a.X + b.X, a.Y + b.Y);
    public static ImagePoint operator -(ImagePoint a, ImagePoint b) => new(a.X - b.X, a.Y - b.Y);
    public static ImagePoint operator *(ImagePoint point, double factor) => new(point.X * factor, point.Y * factor);
}

public sealed record ViewState(double Zoom, double CenterX, double CenterY, int Angle, bool Fit)
{
    public static ViewState Initial { get; } = new(1, 0, 0, 0, false);

    public ImagePoint Center => new(CenterX, CenterY);

    public double FitZoom(double width, double height, double areaWidth, double areaHeight, double dpi)
    {
        if (Angle is 90 or 270)
            (width, height) = (height, width);
        return Math.Min(areaWidth / width, areaHeight / height) * dpi;
    }

    public ImagePoint FromScreen(ImagePoint offset, double dpi) =>
        Center + Rotate(offset * (dpi / Zoom), -Angle);

    public ViewState ZoomAt(ImagePoint offset, double multiplier, double dpi)
    {
        var anchor = FromScreen(offset, dpi);
        double zoom = Math.Clamp(Zoom * multiplier, Math.Min(Zoom, 0.01), Math.Max(Zoom, 32));
        var center = anchor - Rotate(offset * (dpi / zoom), -Angle);
        return this with { Zoom = zoom, CenterX = center.X, CenterY = center.Y, Fit = false };
    }

    public ViewState Pan(ImagePoint delta, double dpi)
    {
        var center = FromScreen(delta * -1, dpi);
        return MoveTo(center);
    }

    public ViewState MoveTo(ImagePoint center) =>
        this with { CenterX = center.X, CenterY = center.Y, Fit = false };

    public ViewState Turn(int delta) => this with { Angle = (Angle + delta + 360) % 360 };

    public ViewState ClampCenter(double width, double height) => this with
    {
        CenterX = Math.Clamp(CenterX, -width / 2, width / 2),
        CenterY = Math.Clamp(CenterY, -height / 2, height / 2)
    };

    public void Validate()
    {
        if (!double.IsFinite(Zoom) || Zoom <= 0 || Zoom > 10000 ||
            !double.IsFinite(CenterX) || !double.IsFinite(CenterY) || Angle is not (0 or 90 or 180 or 270))
            throw new InvalidDataException("Некорректный масштаб, центр или угол поворота.");
    }

    public static ImagePoint Rotate(ImagePoint point, int degrees) => degrees switch
    {
        90 or -270 => new(-point.Y, point.X),
        180 or -180 => new(-point.X, -point.Y),
        270 or -90 => new(point.Y, -point.X),
        _ => point
    };
}
