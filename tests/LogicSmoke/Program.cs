using EtHeadTrack.Tracking;

static QuaternionD AxisAngle(double x, double y, double z, double degrees)
{
    var half = degrees * Math.PI / 360.0;
    var sine = Math.Sin(half);
    return new QuaternionD(Math.Cos(half), x * sine, y * sine, z * sine);
}

static Pose Run(MountMode mode, QuaternionD rotation)
{
    var processor = new PoseProcessor
    {
        MountMode = mode,
        Sensitivity = 1,
        Smoothing = 0,
        DeadZoneDegrees = 0
    };
    processor.Center(new QuaternionD(1, 0, 0, 0));
    return processor.Process(rotation, System.Diagnostics.Stopwatch.GetTimestamp());
}

static void Near(string name, double actual, double expected)
{
    if (Math.Abs(actual - expected) > 0.01)
        throw new Exception($"{name}: expected {expected:F2}, got {actual:F2}");
}

var uprightYaw = Run(
    MountMode.PortraitScreenForward, AxisAngle(0, 1, 0, 10));
Near("upright yaw", uprightYaw.Yaw, 10);
Near("upright yaw pitch coupling", uprightYaw.Pitch, 0);

var uprightPitch = Run(
    MountMode.PortraitScreenForward, AxisAngle(1, 0, 0, 10));
Near("upright pitch", uprightPitch.Pitch, -10);

var uprightRoll = Run(
    MountMode.PortraitScreenForward, AxisAngle(0, 0, 1, 10));
Near("upright roll", uprightRoll.Roll, 10);

var flatYaw = Run(
    MountMode.FlatScreenUp, AxisAngle(0, 0, 1, 10));
Near("flat yaw", flatYaw.Yaw, 10);

var flatPitch = Run(
    MountMode.FlatScreenUp, AxisAngle(1, 0, 0, 10));
Near("flat pitch", flatPitch.Pitch, 10);

var flatRoll = Run(
    MountMode.FlatScreenUp, AxisAngle(0, 1, 0, 10));
Near("flat roll", flatRoll.Roll, -10);

var backwardPitch = Run(
    MountMode.PortraitScreenBackward, AxisAngle(1, 0, 0, 10));
Near("backward portrait pitch", backwardPitch.Pitch, 10);

var landscapeLeftYaw = Run(
    MountMode.LandscapeTopLeft, AxisAngle(1, 0, 0, 10));
Near("landscape top-left yaw", landscapeLeftYaw.Yaw, 10);

var landscapeRightYaw = Run(
    MountMode.LandscapeTopRight, AxisAngle(1, 0, 0, 10));
Near("landscape top-right yaw", landscapeRightYaw.Yaw, -10);

var upsideDownYaw = Run(
    MountMode.PortraitUpsideDown, AxisAngle(0, 1, 0, 10));
Near("upside-down yaw", upsideDownYaw.Yaw, -10);

var flatDownYaw = Run(
    MountMode.FlatScreenDown, AxisAngle(0, 0, 1, 10));
Near("flat screen-down yaw", flatDownYaw.Yaw, -10);

var calibrated = new PoseProcessor
{
    MountMode = MountMode.PortraitScreenForward,
    Sensitivity = 1,
    Smoothing = 0,
    DeadZoneDegrees = 0,
    YawCalibrationGain = 2,
    PitchCalibrationGain = 3
};
calibrated.Center(new QuaternionD(1, 0, 0, 0));
var calibratedYaw = calibrated.Process(
    AxisAngle(0, 1, 0, 10),
    System.Diagnostics.Stopwatch.GetTimestamp());
Near("calibrated yaw gain", calibratedYaw.Yaw, 20);
var rawYaw = calibrated.GetUnshapedPose(AxisAngle(0, 1, 0, 10));
Near("calibration raw yaw", rawYaw.Yaw, 10);

var frequency = System.Diagnostics.Stopwatch.Frequency;
var started = System.Diagnostics.Stopwatch.GetTimestamp();
var autoCenter = new AutoCenterDetector { HoldSeconds = 1.5 };
var autoCenterTriggered = false;
for (var index = 0; index <= 155; index++)
{
    var result = autoCenter.Update(
        AxisAngle(0, 1, 0, 120),
        started + (long)(index * 0.01 * frequency));
    autoCenterTriggered |= result.ShouldCenter;
}
if (!autoCenterTriggered)
    throw new Exception("Auto-center did not trigger at an arbitrary angle.");

var softCenter = new PoseProcessor
{
    Sensitivity = 1,
    Smoothing = 0,
    DeadZoneDegrees = 0
};
var neutral = new QuaternionD(1, 0, 0, 0);
var held = AxisAngle(0, 1, 0, 30);
softCenter.Center(neutral);
var previousYaw = softCenter.Process(held, started).Yaw;
softCenter.BeginSmoothCenter(held, started);
var maximumStep = 0d;
for (var milliseconds = 0; milliseconds <= 20000; milliseconds += 8)
{
    var pose = softCenter.Process(
        held,
        started + (long)(milliseconds / 1000d * frequency));
    maximumStep = Math.Max(
        maximumStep, Math.Abs(previousYaw - pose.Yaw));
    previousYaw = pose.Yaw;
    if (!softCenter.IsCenterTransitioning)
        break;
}
Near("soft center final yaw", previousYaw, 0);
if (maximumStep > 0.02)
    throw new Exception(
        $"Soft-center frame step is too large: {maximumStep:F4}");

Console.WriteLine("Pose, auto-center, and soft-center smoke tests passed.");
