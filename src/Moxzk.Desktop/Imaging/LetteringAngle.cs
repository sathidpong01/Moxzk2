using Avalonia;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class LetteringAngle
{
    internal static double Normalize(double degrees)
    {
        if (!double.IsFinite(degrees)) throw new ArgumentOutOfRangeException(nameof(degrees));
        var value = degrees % 360;
        return value >= 180 ? value - 360 : value < -180 ? value + 360 : value;
    }

    internal static Matrix Rotation(this TextObject text, bool inverse = false)
    {
        if (text.Angle.GetValueOrDefault() == 0) return Matrix.Identity;
        var radians = text.Angle.GetValueOrDefault() * Math.PI / (inverse ? -180 : 180);
        var (s, c) = Math.SinCos(radians);
        var x = text.X + text.Width / 2;
        var y = text.Y + text.Height / 2;
        return new(c, s, -s, c, x - x * c + y * s, y - y * c - x * s);
    }

    internal static Rect RotatedBounds(this TextObject text) =>
        new Rect(text.X, text.Y, text.Width, text.Height).TransformToAABB(text.Rotation());

    internal static Vector RotateDelta(this TextObject text, Vector delta, bool inverse)
    {
        var radians = text.Angle.GetValueOrDefault() * Math.PI / (inverse ? -180 : 180);
        var (s, c) = Math.SinCos(radians);
        return new(c * delta.X - s * delta.Y, s * delta.X + c * delta.Y);
    }

    internal static bool Intersects(this TextObject text, Rect area)
    {
        if (!area.Intersects(text.RotatedBounds())) return false;
        return text.Angle.GetValueOrDefault() == 0 || area.TransformToAABB(text.Rotation(true))
            .Intersects(new Rect(text.X, text.Y, text.Width, text.Height));
    }
}
