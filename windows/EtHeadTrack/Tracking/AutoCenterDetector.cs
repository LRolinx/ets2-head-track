using System.Diagnostics;

namespace EtHeadTrack.Tracking;

internal enum AutoCenterPhase
{
    Disabled,
    WaitingForStability,
    Stabilizing,
    WaitingForMovement,
    Triggered
}

internal readonly record struct AutoCenterResult(
    AutoCenterPhase Phase,
    double Progress,
    bool ShouldCenter,
    QuaternionD CenterQuaternion);

internal sealed class AutoCenterDetector
{
    private const double StabilityDiameterDegrees = 2.0;
    private const double RearmDegrees = 2.5;

    private readonly List<StableSample> _samples = [];
    private bool _armed = true;
    private bool _hasLastCenter;
    private QuaternionD _lastCenter;
    private double _holdSeconds = 3.0;

    public bool Enabled { get; set; } = true;
    public double HoldSeconds
    {
        get => _holdSeconds;
        set => _holdSeconds = Math.Clamp(value, 1.0, 15.0);
    }

    public AutoCenterResult Update(
        QuaternionD quaternion, long receivedAtTicks)
    {
        if (!Enabled)
        {
            ClearSamples();
            return Result(AutoCenterPhase.Disabled);
        }

        quaternion = quaternion.Normalized();
        if (!_armed)
        {
            if (!_hasLastCenter ||
                AngularDistanceDegrees(_lastCenter, quaternion) >= RearmDegrees)
            {
                _armed = true;
                ClearSamples();
                return Result(AutoCenterPhase.WaitingForStability);
            }
            return Result(AutoCenterPhase.WaitingForMovement);
        }

        if (_samples.Count == 0)
        {
            StartCandidate(quaternion, receivedAtTicks);
            return Result(AutoCenterPhase.Stabilizing);
        }

        if (_samples.Any(sample =>
                AngularDistanceDegrees(sample.Quaternion, quaternion) >
                StabilityDiameterDegrees))
        {
            StartCandidate(quaternion, receivedAtTicks);
            return Result(AutoCenterPhase.Stabilizing);
        }

        _samples.Add(new StableSample(quaternion, receivedAtTicks));
        var elapsed = Stopwatch.GetElapsedTime(
            _samples[0].ReceivedAtTicks, receivedAtTicks).TotalSeconds;
        var progress = Math.Clamp(elapsed / HoldSeconds, 0, 1);
        if (elapsed < HoldSeconds)
        {
            return new AutoCenterResult(
                AutoCenterPhase.Stabilizing,
                progress,
                false,
                default);
        }

        var center = AverageQuaternion();
        _armed = false;
        _hasLastCenter = true;
        _lastCenter = center;
        ClearSamples();
        return new AutoCenterResult(
            AutoCenterPhase.Triggered,
            1,
            true,
            center);
    }

    public void Reset()
    {
        _armed = true;
        _hasLastCenter = false;
        ClearSamples();
    }

    public void MarkCentered(QuaternionD center)
    {
        _armed = false;
        _hasLastCenter = true;
        _lastCenter = center.Normalized();
        ClearSamples();
    }

    private void StartCandidate(QuaternionD quaternion, long ticks)
    {
        _samples.Clear();
        _samples.Add(new StableSample(quaternion, ticks));
    }

    private QuaternionD AverageQuaternion()
    {
        var reference = _samples[0].Quaternion;
        var w = 0d;
        var x = 0d;
        var y = 0d;
        var z = 0d;
        foreach (var sample in _samples)
        {
            var q = sample.Quaternion;
            var sign = Dot(reference, q) < 0 ? -1d : 1d;
            w += q.W * sign;
            x += q.X * sign;
            y += q.Y * sign;
            z += q.Z * sign;
        }
        return new QuaternionD(w, x, y, z).Normalized();
    }

    private void ClearSamples() => _samples.Clear();

    private static double Dot(QuaternionD a, QuaternionD b) =>
        a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static double AngularDistanceDegrees(
        QuaternionD a, QuaternionD b)
    {
        var dot = Math.Clamp(Math.Abs(Dot(a, b)), 0, 1);
        return 2 * Math.Acos(dot) * 180 / Math.PI;
    }

    private static AutoCenterResult Result(AutoCenterPhase phase) =>
        new(phase, 0, false, default);

    private readonly record struct StableSample(
        QuaternionD Quaternion,
        long ReceivedAtTicks);
}
