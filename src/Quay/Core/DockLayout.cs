namespace Quay.Core;

/// <summary>Magnification maths. Pure functions, so they are unit-tested and frame-rate independent.</summary>
public static class Magnifier
{
    /// <summary>
    /// Target scale for an icon whose resting centre is <paramref name="distance"/> DIPs from the cursor.
    /// A raised-cosine falloff: full size at the cursor, smoothly back to 1 at <paramref name="spreadIcons"/> icon widths.
    /// </summary>
    public static double Scale(double distance, double baseSize, double maxScale, double spreadIcons)
    {
        if (maxScale <= 1 || baseSize <= 0 || spreadIcons <= 0) return 1;
        double range = baseSize * spreadIcons;
        double d = Math.Abs(distance);
        if (d >= range) return 1;
        double t = (Math.Cos(d / range * Math.PI) + 1) / 2;
        return 1 + (maxScale - 1) * t;
    }

    /// <summary>Exponential approach toward a target, independent of frame rate. Snaps when close.</summary>
    public static double Approach(double current, double target, double dtSeconds, double speed)
    {
        double k = 1 - Math.Exp(-speed * Math.Max(0, dtSeconds));
        double next = current + (target - current) * k;
        return Math.Abs(target - next) < 0.002 ? target : next;
    }

    /// <summary>Launch bounce height in DIPs at time <paramref name="t"/> seconds after launch (0 after 1 s).</summary>
    public static double Bounce(double t, double height)
    {
        if (t < 0 || t >= 1) return 0;
        return Math.Abs(Math.Sin(t * Math.PI * 3)) * height * (1 - t);
    }
}

public readonly record struct SlotRect(double X, double Width);

/// <summary>Positions of dock slots (icons and separators) along the bar.</summary>
public static class DockLayout
{
    /// <summary>Lays slots out left to right. X is relative to the bar's left edge; returns the bar width too.</summary>
    public static (SlotRect[] Slots, double BarWidth) Arrange(IReadOnlyList<double> restWidths, IReadOnlyList<double> scales, double padding, double spacing)
    {
        var slots = new SlotRect[restWidths.Count];
        double x = padding;
        for (int i = 0; i < restWidths.Count; i++)
        {
            double s = i < scales.Count ? scales[i] : 1;
            double w = restWidths[i] * s;
            slots[i] = new SlotRect(x, w);
            x += w + (i < restWidths.Count - 1 ? spacing : 0);
        }
        return (slots, x + padding);
    }

    /// <summary>Resting centres (scale 1). Magnification targets are computed against these so the layout never feeds back on itself.</summary>
    public static double[] RestCenters(IReadOnlyList<double> restWidths, double padding, double spacing)
    {
        var centers = new double[restWidths.Count];
        double x = padding;
        for (int i = 0; i < restWidths.Count; i++)
        {
            centers[i] = x + restWidths[i] / 2;
            x += restWidths[i] + spacing;
        }
        return centers;
    }

    /// <summary>Index of the slot under <paramref name="x"/> (bar coordinates), or -1. Gaps belong to the nearest slot.</summary>
    public static int HitTest(SlotRect[] slots, double x, double spacing)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            double half = spacing / 2;
            if (x >= slots[i].X - half && x < slots[i].X + slots[i].Width + half) return i;
        }
        return -1;
    }
}
