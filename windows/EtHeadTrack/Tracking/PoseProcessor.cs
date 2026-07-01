namespace EtHeadTrack.Tracking;

internal enum MountMode
{
    PortraitScreenForward,
    PortraitScreenBackward,
    LandscapeTopLeft,
    LandscapeTopRight,
    PortraitUpsideDown,
    FlatScreenUp,
    FlatScreenDown
}

internal readonly record struct Pose(double Yaw, double Pitch, double Roll);

internal sealed class PoseProcessor
{
    private QuaternionD? _center;
    private QuaternionD _centerTransitionTo;
    private long _centerTransitionLastTicks;
    private double _centerTransitionSpeed;
    private bool _centerTransitioning;
    private Pose _filtered;
    private long _lastTicks;
    private const double MaximumCenterSpeedDegreesPerSecond = 2.0;
    private const double CenterAccelerationDegreesPerSecondSquared = 3.0;

    public double Sensitivity { get; set; } = 1.5;
    public double Smoothing { get; set; } = 0.35;
    public double DeadZoneDegrees { get; set; } = 0.3;
    public bool InvertYaw { get; set; }
    public bool InvertPitch { get; set; }
    public bool InvertRoll { get; set; }
    public double YawCalibrationGain { get; set; } = 1;
    public double PitchCalibrationGain { get; set; } = 1;
    public double RollCalibrationGain { get; set; } = 1;
    public MountMode MountMode { get; set; } =
        MountMode.PortraitScreenForward;
    public bool IsCenterTransitioning => _centerTransitioning;

    public void Center(QuaternionD current)
    {
        _center = current.Normalized();
        _centerTransitioning = false;
        _centerTransitionSpeed = 0;
        _filtered = default;
        _lastTicks = 0;
    }

    public void BeginSmoothCenter(QuaternionD target, long nowTicks)
    {
        UpdateCenterTransition(nowTicks);
        target = target.Normalized();
        if (_center is null)
        {
            Center(target);
            return;
        }

        var from = _center.Value.Normalized();
        if (Dot(from, target) < 0)
            target = Negated(target);
        _centerTransitionTo = target;
        _centerTransitionLastTicks = nowTicks;
        _centerTransitionSpeed = 0;
        _centerTransitioning = true;
    }

    public void CancelSmoothCenter(long nowTicks)
    {
        UpdateCenterTransition(nowTicks);
        _centerTransitioning = false;
        _centerTransitionSpeed = 0;
    }

    public void ClearCenter()
    {
        _center = null;
        _centerTransitioning = false;
        _centerTransitionSpeed = 0;
        _filtered = default;
        _lastTicks = 0;
    }

    public Pose Process(QuaternionD current, long nowTicks)
    {
        UpdateCenterTransition(nowTicks);
        current = current.Normalized();
        if (_center is null)
        {
            Center(current);
            return default;
        }

        if (Dot(_center.Value, current) < 0)
            current = new QuaternionD(-current.W, -current.X, -current.Y, -current.Z);

        // Android's rotation vector maps device coordinates into world coordinates.
        // This expresses the current device frame relative to the frame saved at Center().
        var raw = GetUnshapedPose(current);

        var yaw = Shape(
            raw.Yaw, InvertYaw, YawCalibrationGain, 170);
        var pitch = Shape(
            raw.Pitch, InvertPitch, PitchCalibrationGain, 85);
        var roll = Shape(
            raw.Roll, InvertRoll, RollCalibrationGain, 70);
        var target = new Pose(yaw, pitch, roll);

        if (_lastTicks == 0)
        {
            _lastTicks = nowTicks;
            _filtered = target;
            return target;
        }

        var dt = Math.Clamp(
            (nowTicks - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency,
            0.001, 0.1);
        _lastTicks = nowTicks;

        // 0 => no filtering. At 100%, the time constant is about 0.45 seconds.
        var tau = Smoothing * Smoothing * 0.45;
        var alpha = tau <= 1e-6 ? 1.0 : 1.0 - Math.Exp(-dt / tau);
        _filtered = new Pose(
            Lerp(_filtered.Yaw, target.Yaw, alpha),
            Lerp(_filtered.Pitch, target.Pitch, alpha),
            Lerp(_filtered.Roll, target.Roll, alpha));
        return _filtered;
    }

    public Pose GetUnshapedPose(QuaternionD current)
    {
        if (_center is null)
            return default;

        current = current.Normalized();
        if (Dot(_center.Value, current) < 0)
            current = new QuaternionD(-current.W, -current.X, -current.Y, -current.Z);

        var relative = (_center.Value.Conjugate() * current).Normalized();
        var matrix = relative.ToRotationMatrix();
        return MountMode switch
        {
            MountMode.PortraitScreenForward => ExtractUpright(matrix),
            MountMode.PortraitScreenBackward =>
                ExtractUpright(Remap(matrix, RotationY(Math.PI))),
            MountMode.LandscapeTopLeft =>
                ExtractUpright(Remap(matrix, RotationZ(Math.PI / 2))),
            MountMode.LandscapeTopRight =>
                ExtractUpright(Remap(matrix, RotationZ(-Math.PI / 2))),
            MountMode.PortraitUpsideDown =>
                ExtractUpright(Remap(matrix, RotationZ(Math.PI))),
            MountMode.FlatScreenUp => ExtractFlat(matrix),
            MountMode.FlatScreenDown =>
                ExtractFlat(Remap(matrix, RotationX(Math.PI))),
            _ => ExtractUpright(matrix)
        };
    }

    private Pose ExtractUpright(double[,] r)
    {
        // Upright phone: yaw about Y, pitch about X, roll about Z.
        var pitchAroundX = Math.Asin(Math.Clamp(-r[1, 2], -1, 1));
        var yawAroundY = Math.Atan2(r[0, 2], r[2, 2]);
        var rollAroundZ = Math.Atan2(r[1, 0], r[1, 1]);
        return new Pose(
            RadiansToDegrees(yawAroundY),
            -RadiansToDegrees(pitchAroundX),
            RadiansToDegrees(rollAroundZ));
    }

    private Pose ExtractFlat(double[,] r)
    {
        // Screen-up phone: yaw about Z, pitch about X, roll about Y.
        var pitchAroundX = Math.Asin(Math.Clamp(r[2, 1], -1, 1));
        var yawAroundZ = Math.Atan2(-r[0, 1], r[1, 1]);
        var rollAroundY = Math.Atan2(-r[2, 0], r[2, 2]);
        return new Pose(
            RadiansToDegrees(yawAroundZ),
            RadiansToDegrees(pitchAroundX),
            -RadiansToDegrees(rollAroundY));
    }

    private double Shape(
        double degrees, bool invert, double calibrationGain, double limit)
    {
        if (invert)
            degrees = -degrees;

        var absolute = Math.Abs(degrees);
        if (absolute <= DeadZoneDegrees)
            return 0;

        var withoutDeadZone = Math.CopySign(absolute - DeadZoneDegrees, degrees);
        return Math.Clamp(
            withoutDeadZone * Sensitivity * calibrationGain,
            -limit, limit);
    }

    private static double Dot(QuaternionD a, QuaternionD b) =>
        a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private void UpdateCenterTransition(long nowTicks)
    {
        if (!_centerTransitioning || _center is null)
            return;

        var dt = Math.Clamp(
            (nowTicks - _centerTransitionLastTicks) /
            (double)System.Diagnostics.Stopwatch.Frequency,
            0, 0.05);
        _centerTransitionLastTicks = nowTicks;
        if (dt <= 0)
            return;

        var remaining = AngularDistanceDegrees(
            _center.Value, _centerTransitionTo);
        if (remaining <= 0.01)
        {
            _center = _centerTransitionTo;
            _centerTransitioning = false;
            _centerTransitionSpeed = 0;
            return;
        }

        // Limit both speed and acceleration so automatic correction feels
        // like an imperceptible drift instead of a camera animation.
        var stoppingSpeed = Math.Sqrt(
            2 * CenterAccelerationDegreesPerSecondSquared * remaining);
        var desiredSpeed = Math.Min(
            MaximumCenterSpeedDegreesPerSecond, stoppingSpeed);
        _centerTransitionSpeed = MoveTowards(
            _centerTransitionSpeed,
            desiredSpeed,
            CenterAccelerationDegreesPerSecondSquared * dt);
        var step = Math.Min(remaining, _centerTransitionSpeed * dt);
        _center = Slerp(
            _center.Value, _centerTransitionTo, step / remaining);
    }

    private static QuaternionD Slerp(
        QuaternionD from, QuaternionD to, double amount)
    {
        from = from.Normalized();
        to = to.Normalized();
        var dot = Dot(from, to);
        if (dot < 0)
        {
            to = Negated(to);
            dot = -dot;
        }
        dot = Math.Clamp(dot, -1, 1);
        if (dot > 0.9995)
        {
            return new QuaternionD(
                from.W + (to.W - from.W) * amount,
                from.X + (to.X - from.X) * amount,
                from.Y + (to.Y - from.Y) * amount,
                from.Z + (to.Z - from.Z) * amount).Normalized();
        }

        var angle = Math.Acos(dot);
        var sinAngle = Math.Sin(angle);
        var fromWeight = Math.Sin((1 - amount) * angle) / sinAngle;
        var toWeight = Math.Sin(amount * angle) / sinAngle;
        return new QuaternionD(
            from.W * fromWeight + to.W * toWeight,
            from.X * fromWeight + to.X * toWeight,
            from.Y * fromWeight + to.Y * toWeight,
            from.Z * fromWeight + to.Z * toWeight).Normalized();
    }

    private static QuaternionD Negated(QuaternionD value) =>
        new(-value.W, -value.X, -value.Y, -value.Z);

    private static double AngularDistanceDegrees(
        QuaternionD a, QuaternionD b)
    {
        var dot = Math.Clamp(Math.Abs(Dot(
            a.Normalized(), b.Normalized())), 0, 1);
        return 2 * Math.Acos(dot) * 180 / Math.PI;
    }

    private static double MoveTowards(
        double current, double target, double maximumDelta)
    {
        if (Math.Abs(target - current) <= maximumDelta)
            return target;
        return current + Math.CopySign(maximumDelta, target - current);
    }

    private static double RadiansToDegrees(double value) => value * 180.0 / Math.PI;
    private static double Lerp(double from, double to, double alpha) =>
        from + (to - from) * alpha;

    private static double[,] Remap(double[,] rotation, double[,] mounting)
    {
        // Convert a relative device rotation into the canonical portrait,
        // screen-forward frame: M * Rdevice * transpose(M).
        return Multiply(
            Multiply(mounting, rotation),
            Transpose(mounting));
    }

    private static double[,] RotationX(double angle)
    {
        var c = Math.Cos(angle);
        var s = Math.Sin(angle);
        return new[,]
        {
            { 1d, 0d, 0d },
            { 0d, c, -s },
            { 0d, s, c }
        };
    }

    private static double[,] RotationY(double angle)
    {
        var c = Math.Cos(angle);
        var s = Math.Sin(angle);
        return new[,]
        {
            { c, 0d, s },
            { 0d, 1d, 0d },
            { -s, 0d, c }
        };
    }

    private static double[,] RotationZ(double angle)
    {
        var c = Math.Cos(angle);
        var s = Math.Sin(angle);
        return new[,]
        {
            { c, -s, 0d },
            { s, c, 0d },
            { 0d, 0d, 1d }
        };
    }

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        var result = new double[3, 3];
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3; column++)
        for (var k = 0; k < 3; k++)
            result[row, column] += a[row, k] * b[k, column];
        return result;
    }

    private static double[,] Transpose(double[,] matrix)
    {
        var result = new double[3, 3];
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3; column++)
            result[row, column] = matrix[column, row];
        return result;
    }
}
