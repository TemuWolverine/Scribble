using Scribble.Models;

namespace Scribble.Processing;

/// <summary>
/// A simplified Bezier vertex with relative left/right control handles.
/// </summary>
public readonly record struct BezierVertex(
    double X,
    double Y,
    double LeftHandleX,
    double LeftHandleY,
    double RightHandleX,
    double RightHandleY);

/// <summary>
/// Simplifies raw stylus samples and fits smooth cubic Bezier handles.
/// </summary>
public static class StrokeSmoother
{
    /// <summary>
    /// Ramer-Douglas-Peucker simplification preserving start/end points, pressure, and timestamps.
    /// </summary>
    public static IReadOnlyList<StrokePoint> SimplifyRdp(IReadOnlyList<StrokePoint> points, double epsilon = 1.5)
    {
        if (points.Count <= 2)
        {
            return points;
        }

        var keep = new bool[points.Count];
        keep[0] = true;
        keep[^1] = true;

        SimplifyRange(points, 0, points.Count - 1, epsilon, keep);

        var result = new List<StrokePoint>();
        for (int i = 0; i < points.Count; i++)
        {
            if (keep[i])
            {
                result.Add(points[i]);
            }
        }
        return result;
    }

    private static void SimplifyRange(
        IReadOnlyList<StrokePoint> points,
        int start,
        int end,
        double epsilon,
        bool[] keep)
    {
        if (end - start < 2)
        {
            return;
        }

        double maxDist = 0;
        int maxIdx = start;

        var a = points[start];
        var b = points[end];

        for (int i = start + 1; i < end; i++)
        {
            double dist = PerpendicularDistance(points[i], a, b);
            if (dist > maxDist)
            {
                maxDist = dist;
                maxIdx = i;
            }
        }

        if (maxDist > epsilon)
        {
            keep[maxIdx] = true;
            SimplifyRange(points, start, maxIdx, epsilon, keep);
            SimplifyRange(points, maxIdx, end, epsilon, keep);
        }
    }

    private static double PerpendicularDistance(StrokePoint p, StrokePoint a, StrokePoint b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq <= 1e-9)
        {
            double ox = p.X - a.X;
            double oy = p.Y - a.Y;
            return Math.Sqrt(ox * ox + oy * oy);
        }

        double cross = Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X);
        return cross / Math.Sqrt(lenSq);
    }

    /// <summary>
    /// Refines a captured stroke by preserving sharp corners, applying symmetric fairing passes
    /// to eliminate micro-jitter, tapering endpoint pressure, and subdividing long curves with
    /// centripetal Catmull-Rom interpolation.
    /// </summary>
    public static IReadOnlyList<StrokePoint> SmoothStroke(
        IReadOnlyList<StrokePoint> points,
        double smoothingLevel = 0.5)
    {
        if (points.Count <= 2 || smoothingLevel <= 0.01)
        {
            return points;
        }

        double s = Math.Clamp(smoothingLevel, 0.0, 1.0);
        int count = points.Count;

        // 1. Detect intentional sharp corners so fairing never rounds off letters or geometric vertices
        var isCorner = new bool[count];
        isCorner[0] = true;
        isCorner[^1] = true;

        for (int i = 1; i < count - 1; i++)
        {
            double vx1 = points[i].X - points[i - 1].X;
            double vy1 = points[i].Y - points[i - 1].Y;
            double vx2 = points[i + 1].X - points[i].X;
            double vy2 = points[i + 1].Y - points[i].Y;

            double len1 = Math.Sqrt(vx1 * vx1 + vy1 * vy1);
            double len2 = Math.Sqrt(vx2 * vx2 + vy2 * vy2);
            if (len1 > 0.5 && len2 > 0.5)
            {
                double dot = vx1 * vx2 + vy1 * vy2;
                double cos = Math.Clamp(dot / (len1 * len2), -1.0, 1.0);
                double angleDeg = Math.Acos(cos) * (180.0 / Math.PI);
                if (angleDeg >= 65.0)
                {
                    isCorner[i] = true;
                }
            }
        }

        // 2. Corner-preserving symmetric fairing passes
        int passes = s < 0.35 ? 1 : (s < 0.75 ? 2 : 3);
        double weight = 0.15 + 0.15 * s;
        double centerWeight = 1.0 - 2.0 * weight;

        var current = new StrokePoint[count];
        for (int i = 0; i < count; i++)
        {
            current[i] = points[i];
        }
        var scratch = new StrokePoint[count];

        for (int pass = 0; pass < passes; pass++)
        {
            scratch[0] = current[0];
            scratch[^1] = current[^1];

            for (int i = 1; i < count - 1; i++)
            {
                if (isCorner[i])
                {
                    scratch[i] = current[i];
                    continue;
                }

                var prev = current[i - 1];
                var curr = current[i];
                var next = current[i + 1];

                double nx = centerWeight * curr.X + weight * (prev.X + next.X);
                double ny = centerWeight * curr.Y + weight * (prev.Y + next.Y);
                float np = (float)(centerWeight * curr.Pressure + weight * (prev.Pressure + next.Pressure));

                scratch[i] = curr with
                {
                    X = nx,
                    Y = ny,
                    Pressure = Math.Clamp(np, 0.08f, 1.0f)
                };
            }

            (current, scratch) = (scratch, current);
        }

        // 3. Soft pressure taper at stroke start and end to avoid pen-down/up blobs
        float p0 = current[0].Pressure;
        float p1 = current[1].Pressure;
        float pLast = current[^1].Pressure;
        float pPrevLast = current[^2].Pressure;

        current[0] = current[0] with
        {
            Pressure = Math.Clamp(Math.Min(p0, (p0 + p1) * 0.5f), 0.08f, 1.0f)
        };
        current[^1] = current[^1] with
        {
            Pressure = Math.Clamp(Math.Min(pLast, (pLast + pPrevLast) * 0.5f), 0.08f, 1.0f)
        };

        if (count >= 4)
        {
            float p2 = current[2].Pressure;
            float pPrev2 = current[^3].Pressure;
            current[1] = current[1] with
            {
                Pressure = Math.Clamp(Math.Min(p1, (p1 + p2) * 0.5f), 0.08f, 1.0f)
            };
            current[^2] = current[^2] with
            {
                Pressure = Math.Clamp(Math.Min(pPrevLast, (pPrevLast + pPrev2) * 0.5f), 0.08f, 1.0f)
            };
        }

        // 4. Centripetal Catmull-Rom curve subdivision for smooth canvas rendering and playback
        var result = new List<StrokePoint>(count * 2) { current[0] };
        double lastTimestamp = current[0].TimestampMs;

        for (int i = 0; i < count - 1; i++)
        {
            var pt1 = current[i];
            var pt2 = current[i + 1];
            double dist = Distance(pt1.X, pt1.Y, pt2.X, pt2.Y);

            var pt0 = (i == 0 || isCorner[i]) ? pt1 : current[i - 1];
            var pt3 = (i + 1 == count - 1 || isCorner[i + 1]) ? pt2 : current[i + 2];

            double d01 = Distance(pt0.X, pt0.Y, pt1.X, pt1.Y);
            double d23 = Distance(pt2.X, pt2.Y, pt3.X, pt3.Y);

            if (dist > 4.0 && (d01 > 1e-6 || d23 > 1e-6))
            {
                int steps = Math.Clamp((int)Math.Ceiling(dist / 3.5), 2, 6);
                for (int step = 1; step < steps; step++)
                {
                    double u = step / (double)steps;
                    var (sx, sy) = EvaluateCentripetalCatmullRom(pt0, pt1, pt2, pt3, u);
                    float sp = Math.Clamp((float)(pt1.Pressure + (pt2.Pressure - pt1.Pressure) * u), 0.08f, 1.0f);
                    double ts = pt1.TimestampMs + (pt2.TimestampMs - pt1.TimestampMs) * u;
                    ts = Math.Max(lastTimestamp, ts);
                    lastTimestamp = ts;
                    result.Add(new StrokePoint(sx, sy, sp, ts));
                }
            }

            double knotTs = Math.Max(lastTimestamp, pt2.TimestampMs);
            lastTimestamp = knotTs;
            result.Add(pt2 with { TimestampMs = knotTs });
        }

        return result;
    }

    private static (double X, double Y) EvaluateCentripetalCatmullRom(
        StrokePoint p0,
        StrokePoint p1,
        StrokePoint p2,
        StrokePoint p3,
        double u)
    {
        double d01 = Distance(p0.X, p0.Y, p1.X, p1.Y);
        double d12 = Distance(p1.X, p1.Y, p2.X, p2.Y);
        double d23 = Distance(p2.X, p2.Y, p3.X, p3.Y);

        double dt01 = d01 > 1e-6 ? Math.Sqrt(d01) : 0.0;
        double dt12 = Math.Max(1e-6, Math.Sqrt(d12));
        double dt23 = d23 > 1e-6 ? Math.Sqrt(d23) : 0.0;

        double t0 = 0.0;
        double t1 = dt01;
        double t2 = t1 + dt12;
        double t3 = t2 + dt23;
        double t = t1 + u * dt12;

        var a1 = dt01 > 1e-9
            ? LerpPoint(p0.X, p0.Y, p1.X, p1.Y, (t - t0) / dt01)
            : (p1.X, p1.Y);
        var a2 = LerpPoint(p1.X, p1.Y, p2.X, p2.Y, (t - t1) / dt12);
        var a3 = dt23 > 1e-9
            ? LerpPoint(p2.X, p2.Y, p3.X, p3.Y, (t - t2) / dt23)
            : (p2.X, p2.Y);

        var b1 = LerpPoint(a1.X, a1.Y, a2.X, a2.Y, (t - t0) / (t2 - t0));
        var b2 = LerpPoint(a2.X, a2.Y, a3.X, a3.Y, (t - t1) / (t3 - t1));
        return LerpPoint(b1.X, b1.Y, b2.X, b2.Y, (t - t1) / dt12);
    }

    private static (double X, double Y) LerpPoint(double x1, double y1, double x2, double y2, double t) =>
        (x1 + (x2 - x1) * t, y1 + (y2 - y1) * t);

    private static double Distance(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));

    /// <summary>
    /// Computes smooth centripetal Catmull-Rom-derived cubic Bezier handles for a sequence of points.
    /// Coordinates are kept in the input coordinate space; handles are relative to each vertex and
    /// clamped to prevent overshoot on uneven chord lengths.
    /// </summary>
    public static IReadOnlyList<BezierVertex> FitBezierCurve(
        IReadOnlyList<(double X, double Y)> points,
        double tension = 0.25)
    {
        int n = points.Count;
        if (n == 0)
        {
            return [];
        }

        if (n == 1)
        {
            return [new BezierVertex(points[0].X, points[0].Y, 0, 0, 0, 0)];
        }

        double tensionScale = tension / 0.25;
        var result = new BezierVertex[n];

        for (int i = 0; i < n; i++)
        {
            var curr = points[i];

            if (i == 0)
            {
                var next = points[1];
                double dx = next.X - curr.X;
                double dy = next.Y - curr.Y;
                double dNext = Math.Sqrt(dx * dx + dy * dy);
                double rx = dx * (1.0 / 3.0) * tensionScale;
                double ry = dy * (1.0 / 3.0) * tensionScale;
                ClampHandle(ref rx, ref ry, dNext / 3.0);
                result[i] = new BezierVertex(curr.X, curr.Y, 0, 0, rx, ry);
                continue;
            }

            if (i == n - 1)
            {
                var prev = points[n - 2];
                double dx = prev.X - curr.X;
                double dy = prev.Y - curr.Y;
                double dPrev = Math.Sqrt(dx * dx + dy * dy);
                double lx = dx * (1.0 / 3.0) * tensionScale;
                double ly = dy * (1.0 / 3.0) * tensionScale;
                ClampHandle(ref lx, ref ly, dPrev / 3.0);
                result[i] = new BezierVertex(curr.X, curr.Y, lx, ly, 0, 0);
                continue;
            }

            var pPrev = points[i - 1];
            var pNext = points[i + 1];
            double v1x = curr.X - pPrev.X;
            double v1y = curr.Y - pPrev.Y;
            double v2x = pNext.X - curr.X;
            double v2y = pNext.Y - curr.Y;

            double d0 = Math.Sqrt(v1x * v1x + v1y * v1y);
            double d1 = Math.Sqrt(v2x * v2x + v2y * v2y);

            if (d0 < 1e-9 || d1 < 1e-9)
            {
                result[i] = new BezierVertex(curr.X, curr.Y, 0, 0, 0, 0);
                continue;
            }

            double dot = v1x * v2x + v1y * v2y;
            double cos = Math.Clamp(dot / (d0 * d1), -1.0, 1.0);
            double angleDeg = Math.Acos(cos) * (180.0 / Math.PI);
            double cornerScale = angleDeg >= 80.0
                ? Math.Clamp((105.0 - angleDeg) / 25.0, 0.0, 1.0)
                : 1.0;

            double dt0 = Math.Sqrt(d0);
            double dt1 = Math.Sqrt(d1);
            double dtSum = dt0 + dt1;
            double denom0 = dt0 * dtSum;
            double denom1 = dt1 * dtSum;

            double mx = (dt1 * v1x) / denom0 + (dt0 * v2x) / denom1;
            double my = (dt1 * v1y) / denom0 + (dt0 * v2y) / denom1;

            double handleFactor = (tensionScale / 3.0) * cornerScale;
            double leftX = -mx * dt0 * handleFactor;
            double leftY = -my * dt0 * handleFactor;
            double rightX = mx * dt1 * handleFactor;
            double rightY = my * dt1 * handleFactor;

            ClampHandle(ref leftX, ref leftY, d0 / 3.0);
            ClampHandle(ref rightX, ref rightY, d1 / 3.0);

            result[i] = new BezierVertex(curr.X, curr.Y, leftX, leftY, rightX, rightY);
        }

        return result;
    }

    private static void ClampHandle(ref double hx, ref double hy, double maxLength)
    {
        double len = Math.Sqrt(hx * hx + hy * hy);
        if (len > maxLength && len > 1e-12)
        {
            double scale = maxLength / len;
            hx *= scale;
            hy *= scale;
        }
    }

    /// <summary>
    /// Compresses long idle pauses between consecutive strokes so the exported animation
    /// doesn't have dead air while the user was thinking between strokes.
    /// </summary>
    public static IReadOnlyList<Stroke> CompressIdleGaps(
        IReadOnlyList<Stroke> strokes,
        double maxGapMs = 450.0)
    {
        if (strokes.Count == 0)
        {
            return [];
        }

        var ordered = strokes
            .Where(s => s.Points.Count > 0)
            .OrderBy(s => s.StartTimeMs)
            .ToList();

        if (ordered.Count == 0)
        {
            return [];
        }

        var adjusted = new List<Stroke>(ordered.Count);
        double cumulativeShift = ordered[0].StartTimeMs; // Shift first stroke to start at t=0
        double prevEndAfterShift = 0;

        for (int i = 0; i < ordered.Count; i++)
        {
            var src = ordered[i];
            if (i > 0)
            {
                double currentStart = src.StartTimeMs - cumulativeShift;
                double gap = currentStart - prevEndAfterShift;
                if (gap > maxGapMs)
                {
                    cumulativeShift += gap - maxGapMs;
                }
            }

            var newPoints = new List<StrokePoint>(src.Points.Count);
            foreach (var pt in src.Points)
            {
                newPoints.Add(pt with { TimestampMs = Math.Max(0, pt.TimestampMs - cumulativeShift) });
            }

            var copy = new Stroke
            {
                Id = src.Id,
                Color = src.Color,
                BaseWidth = src.BaseWidth,
                Points = newPoints
            };
            adjusted.Add(copy);
            prevEndAfterShift = copy.EndTimeMs;
        }

        return adjusted;
    }
}
