using System.Windows;
using System.Windows.Threading;
using EtHeadTrack.Tracking;

namespace EtHeadTrack;

internal sealed record CalibrationResult(
    bool InvertYaw,
    bool InvertPitch,
    double YawGain,
    double PitchGain);

public partial class CalibrationWindow : Window
{
    private readonly Func<QuaternionD?> _getQuaternion;
    private readonly Action<QuaternionD> _center;
    private readonly Func<QuaternionD, Pose> _getRawPose;
    private readonly DispatcherTimer _timer =
        new() { Interval = TimeSpan.FromMilliseconds(50) };

    private int _stage;
    private double _leftYaw;
    private double _rightYaw;
    private double _upPitch;
    private double _downPitch;

    private static readonly string[] Instructions =
    {
        "把手机摆在平时驾驶时的正中姿势，然后记录中心。",
        "从中心向左转到舒适的最大观察角度，然后记录。",
        "从中心向右转到舒适的最大观察角度，然后记录。",
        "回到中心，再向上看到舒适的最大角度，然后记录。",
        "从中心向下看到舒适的最大角度，然后记录。"
    };

    internal CalibrationResult? Result { get; private set; }

    internal CalibrationWindow(
        Func<QuaternionD?> getQuaternion,
        Action<QuaternionD> center,
        Func<QuaternionD, Pose> getRawPose)
    {
        InitializeComponent();
        _getQuaternion = getQuaternion;
        _center = center;
        _getRawPose = getRawPose;
        UpdateStage();
        _timer.Tick += (_, _) => UpdateLivePose();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateLivePose()
    {
        var quaternion = _getQuaternion();
        if (quaternion is null)
        {
            LivePoseText.Text = "等待手机姿态…";
            return;
        }

        if (_stage == 0)
        {
            LivePoseText.Text = "手机已连接，可以记录中心";
            return;
        }

        var pose = _getRawPose(quaternion.Value);
        LivePoseText.Text =
            $"Yaw {pose.Yaw,7:F1}°   Pitch {pose.Pitch,7:F1}°";
    }

    private void RecordButton_OnClick(
        object sender, RoutedEventArgs e)
    {
        var quaternion = _getQuaternion();
        if (quaternion is null)
        {
            ErrorText.Text = "没有收到手机姿态，请先连接手机。";
            return;
        }

        ErrorText.Text = "";
        if (_stage == 0)
        {
            _center(quaternion.Value);
            _stage++;
            UpdateStage();
            return;
        }

        var pose = _getRawPose(quaternion.Value);
        var value = _stage <= 2 ? pose.Yaw : pose.Pitch;
        var minimum = _stage <= 2 ? 8.0 : 5.0;
        if (Math.Abs(value) < minimum)
        {
            ErrorText.Text =
                $"转动幅度太小（至少 {minimum:F0}°），请从中心明显转动后再记录。";
            return;
        }

        switch (_stage)
        {
            case 1: _leftYaw = value; break;
            case 2: _rightYaw = value; break;
            case 3: _upPitch = value; break;
            case 4: _downPitch = value; break;
        }

        _stage++;
        if (_stage < Instructions.Length)
        {
            UpdateStage();
            return;
        }

        FinishCalibration();
    }

    private void FinishCalibration()
    {
        if (Math.Sign(_leftYaw) == Math.Sign(_rightYaw))
        {
            _stage = 1;
            ErrorText.Text = "左右记录在同一方向，请重新记录左侧与右侧。";
            UpdateStage(keepError: true);
            return;
        }

        if (Math.Sign(_upPitch) == Math.Sign(_downPitch))
        {
            _stage = 3;
            ErrorText.Text = "上下记录在同一方向，请重新记录上方与下方。";
            UpdateStage(keepError: true);
            return;
        }

        var yawRange =
            (Math.Abs(_leftYaw) + Math.Abs(_rightYaw)) / 2;
        var pitchRange =
            (Math.Abs(_upPitch) + Math.Abs(_downPitch)) / 2;
        Result = new CalibrationResult(
            InvertYaw: _leftYaw < 0,
            InvertPitch: _upPitch < 0,
            YawGain: Math.Clamp(90.0 / yawRange, 0.4, 6.0),
            PitchGain: Math.Clamp(45.0 / pitchRange, 0.4, 6.0));
        DialogResult = true;
    }

    private void UpdateStage(bool keepError = false)
    {
        StepText.Text = $"步骤 {_stage + 1} / {Instructions.Length}";
        InstructionText.Text = Instructions[_stage];
        RecordButton.Content =
            _stage == 0 ? "记录中心" : "记录这个位置";
        if (!keepError)
            ErrorText.Text = "";
    }

}
