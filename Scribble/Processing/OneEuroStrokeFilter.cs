using Scribble.Models;

namespace Scribble.Processing;

/// <summary>
/// Real-time velocity-adaptive 1€ (One-Euro) filter for stylus X, Y, and pressure samples.
/// Suppresses jitter at low pointer speeds while preserving responsiveness during fast handwriting.
/// </summary>
public sealed class OneEuroStrokeFilter
{
    private readonly OneEuroChannel _xChannel;
    private readonly OneEuroChannel _yChannel;
    private readonly OneEuroChannel _pressureChannel;
    private bool _hasFirstPoint;
    private double _lastTimestampMs;

    public double SmoothingLevel { get; }

    public OneEuroStrokeFilter(double smoothingLevel = 0.5)
    {
        SmoothingLevel = Math.Clamp(smoothingLevel, 0.0, 1.0);

        double posMinCutoff = 3.8 * Math.Pow(0.14, SmoothingLevel);
        double posBeta = 0.045 * Math.Pow(0.18, SmoothingLevel);
        double pressureMinCutoff = 2.5 * Math.Pow(0.3, SmoothingLevel);

        _xChannel = new OneEuroChannel(posMinCutoff, posBeta);
        _yChannel = new OneEuroChannel(posMinCutoff, posBeta);
        _pressureChannel = new OneEuroChannel(pressureMinCutoff, beta: 0.5);
    }

    public StrokePoint Filter(StrokePoint raw)
    {
        if (SmoothingLevel <= 0.01)
        {
            _lastTimestampMs = raw.TimestampMs;
            return raw;
        }

        if (!_hasFirstPoint)
        {
            _hasFirstPoint = true;
            _lastTimestampMs = raw.TimestampMs;
            _xChannel.Initialize(raw.X);
            _yChannel.Initialize(raw.Y);
            _pressureChannel.Initialize(raw.Pressure);
            return raw;
        }

        double dtSeconds = (raw.TimestampMs - _lastTimestampMs) / 1000.0;
        if (dtSeconds <= 1e-5)
        {
            dtSeconds = 1.0 / 240.0;
        }
        else
        {
            dtSeconds = Math.Clamp(dtSeconds, 0.0005, 0.25);
        }

        _lastTimestampMs = Math.Max(_lastTimestampMs, raw.TimestampMs);

        double fx = _xChannel.Filter(raw.X, dtSeconds);
        double fy = _yChannel.Filter(raw.Y, dtSeconds);
        double fp = _pressureChannel.Filter(raw.Pressure, dtSeconds);
        float clampedPressure = Math.Clamp((float)fp, 0.08f, 1.0f);

        return new StrokePoint(fx, fy, clampedPressure, _lastTimestampMs);
    }

    public void Reset()
    {
        _hasFirstPoint = false;
        _lastTimestampMs = 0;
        _xChannel.Reset();
        _yChannel.Reset();
        _pressureChannel.Reset();
    }

    private sealed class OneEuroChannel(double minCutoff, double beta, double dCutoff = 1.0)
    {
        private bool _initialized;
        private double _x;
        private double _dx;

        public void Initialize(double value)
        {
            _x = value;
            _dx = 0;
            _initialized = true;
        }

        public void Reset()
        {
            _initialized = false;
            _x = 0;
            _dx = 0;
        }

        public double Filter(double value, double dtSeconds)
        {
            double dt = dtSeconds <= 1e-6 ? 1.0 / 120.0 : Math.Clamp(dtSeconds, 0.0005, 0.25);

            if (!_initialized)
            {
                Initialize(value);
                return value;
            }

            double dx = (value - _x) / dt;
            double alphaD = Alpha(dCutoff, dt);
            _dx += alphaD * (dx - _dx);

            double cutoff = minCutoff + beta * Math.Abs(_dx);
            double alpha = Alpha(cutoff, dt);
            _x += alpha * (value - _x);
            return _x;
        }

        private static double Alpha(double cutoff, double dtSeconds)
        {
            double dt = dtSeconds <= 1e-6 ? 1.0 / 120.0 : Math.Clamp(dtSeconds, 0.0005, 0.25);
            double tau = 1.0 / (2.0 * Math.PI * Math.Max(0.01, cutoff));
            return 1.0 / (1.0 + tau / dt);
        }
    }
}
