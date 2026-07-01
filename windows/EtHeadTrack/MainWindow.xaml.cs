using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using EtHeadTrack.Integration;
using EtHeadTrack.Output;
using EtHeadTrack.Tracking;
using EtHeadTrack.Transport;

namespace EtHeadTrack;

public partial class MainWindow : Window
{
    private const int HotkeyId = 0x4554;
    private const int WmHotkey = 0x0312;
    private const uint VkF9 = 0x78;

    private readonly PhoneReceiver _receiver = new();
    private readonly PoseProcessor _processor = new();
    private readonly AutoCenterDetector _autoCenter = new();
    private readonly AdbService _adb = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DispatcherTimer _outputTimer =
        new(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(8) };

    private FreeTrackOutput? _freeTrack;
    private PhoneSample _lastSample;
    private bool _hasSample;
    private bool _wasConnected;
    private bool _conflictingHeadTrack;
    private bool _initialized;
    private int _centerPending;
    private long _lastIntegrationCheck;
    private long _lastUiRefresh;
    private long _lastAutoCenterPhoneTimestamp;
    private long _lastAutoCenterTriggeredTicks;
    private QuaternionD _autoCenterTransitionTarget;
    private bool _hasAutoCenterTransitionTarget;
    private AutoCenterPhase _autoCenterPhase =
        AutoCenterPhase.WaitingForStability;
    private double _autoCenterProgress;
    private bool _autoCenterPaused;
    private HwndSource? _windowSource;
    private readonly AxisAngleRotation3D _previewYaw =
        new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _previewPitch =
        new(new Vector3D(1, 0, 0), 0);
    private readonly AxisAngleRotation3D _previewRoll =
        new(new Vector3D(0, 0, 1), 0);
    private readonly AxisAngleRotation3D _previewMount =
        new(new Vector3D(0, 1, 0), 0);
    private MountMode? _previewMountMode;

    private static readonly string[] MountModeNames =
    {
        "竖直 · 竖屏 · 屏幕朝前",
        "竖直 · 竖屏 · 屏幕朝后",
        "竖直 · 横屏 · 手机顶部朝左",
        "竖直 · 横屏 · 手机顶部朝右",
        "竖直 · 竖屏倒置",
        "平放 · 屏幕朝上",
        "平放 · 屏幕朝下"
    };

    private static readonly string[] SensorRateNames =
    {
        "50 Hz · 省电",
        "100 Hz · 推荐",
        "200 Hz · 最高"
    };

    public MainWindow()
    {
        InitializeComponent();
        InitializePosePreview();
        MountModeCombo.ItemsSource = MountModeNames;
        SensorRateCombo.ItemsSource = SensorRateNames;
        WifiInfoText.Text =
            $"{GetLanAddress()}:4242　配对码 {_receiver.PairingCode}";
        ScrcpyButton.IsEnabled = _adb.ScrcpyPath is not null;
        LoadSettings();
        _receiver.SetSensorRate(GetSelectedSensorRate());
        UpdatePreviewMount((MountMode)Math.Clamp(
            MountModeCombo.SelectedIndex, 0, MountModeNames.Length - 1));
        UpdateTuningLabels();
        _initialized = true;

        Loaded += OnLoaded;
        Closing += OnClosing;
        SourceInitialized += OnSourceInitialized;
        _outputTimer.Tick += OutputTimer_OnTick;
        _receiver.CenterRequested += () =>
            Interlocked.Exchange(ref _centerPending, 1);
        _receiver.SensorRateConfirmed += rate =>
            Dispatcher.BeginInvoke(() =>
                AppendLog($"手机已确认采样率：{rate} Hz"));
        _receiver.Log += message =>
            Dispatcher.BeginInvoke(() => AppendLog(message));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _receiver.Start(WifiEnabledCheck.IsChecked == true);
        timeBeginPeriod(1);
        _outputTimer.Start();
        AppendLog($"ADB：{_adb.AdbPath ?? "未找到"}");
        AppendLog("F9 可随时居中 · FreeTrack 输出约 125 Hz");
        RefreshIntegrationStatus();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(WindowProc);
        RegisterHotKey(handle, HotkeyId, 0, VkF9);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _outputTimer.Stop();
        timeEndPeriod(1);
        SaveSettings();
        if (!_conflictingHeadTrack)
            _freeTrack?.WriteNeutral();
        _receiver.Dispose();
        _freeTrack?.Dispose();

        var handle = new WindowInteropHelper(this).Handle;
        UnregisterHotKey(handle, HotkeyId);
        _windowSource?.RemoveHook(WindowProc);
    }

    private void OutputTimer_OnTick(object? sender, EventArgs e)
    {
        ApplyControls();
        var nowTicks = Stopwatch.GetTimestamp();
        var refreshUi =
            Stopwatch.GetElapsedTime(_lastUiRefresh, nowTicks)
                .TotalMilliseconds >= 33;
        var phoneConnected = _receiver.IsConnected;

        if (phoneConnected && _receiver.TryGetLatest(out var sample))
        {
            _lastSample = sample;
            _hasSample = true;
            if (Interlocked.Exchange(ref _centerPending, 0) == 1)
            {
                _processor.Center(sample.Quaternion);
                ResetAutoCenterAfterManualCenter();
                AppendLog("已居中");
            }

            if (_processor.IsCenterTransitioning &&
                _hasAutoCenterTransitionTarget &&
                QuaternionAngularDistanceDegrees(
                    sample.Quaternion,
                    _autoCenterTransitionTarget) >= 2.5)
            {
                _processor.CancelSmoothCenter(nowTicks);
                _hasAutoCenterTransitionTarget = false;
                _lastAutoCenterTriggeredTicks = 0;
                AppendLog("检测到姿态移动，无感居中已暂停");
            }
            var wasAutoCenterTransitioning =
                _processor.IsCenterTransitioning &&
                _hasAutoCenterTransitionTarget;
            var pose = _processor.Process(sample.Quaternion, nowTicks);
            if (wasAutoCenterTransitioning &&
                !_processor.IsCenterTransitioning)
            {
                _lastAutoCenterTriggeredTicks = nowTicks;
            }
            if (!_processor.IsCenterTransitioning)
                _hasAutoCenterTransitionTarget = false;
            var previewPose = _processor.GetUnshapedPose(sample.Quaternion);
            if (!_autoCenterPaused &&
                sample.PhoneTimestamp != _lastAutoCenterPhoneTimestamp)
            {
                _lastAutoCenterPhoneTimestamp = sample.PhoneTimestamp;
                var autoCenter = _autoCenter.Update(
                    sample.Quaternion,
                    sample.ReceivedAtTicks);
                _autoCenterPhase = autoCenter.Phase;
                _autoCenterProgress = autoCenter.Progress;
                if (autoCenter.ShouldCenter)
                {
                    _processor.BeginSmoothCenter(
                        autoCenter.CenterQuaternion, nowTicks);
                    _autoCenterTransitionTarget =
                        autoCenter.CenterQuaternion;
                    _hasAutoCenterTransitionTarget = true;
                    pose = _processor.Process(sample.Quaternion, nowTicks);
                    previewPose =
                        _processor.GetUnshapedPose(sample.Quaternion);
                    _lastAutoCenterTriggeredTicks = nowTicks;
                    AppendLog(
                        $"自动专注点：稳定 {_autoCenter.HoldSeconds:F1} 秒，" +
                        "开始无感居中");
                }
            }
            UpdatePosePreview(previewPose, true);
            if (!_conflictingHeadTrack)
                _freeTrack?.WritePose(pose.Yaw, pose.Pitch, pose.Roll);

            if (refreshUi)
            {
                YawValueText.Text = $"{pose.Yaw:F1}°";
                PitchValueText.Text = $"{pose.Pitch:F1}°";
                RollValueText.Text = $"{pose.Roll:F1}°";
            }
        }
        else
        {
            if (_wasConnected)
            {
                _processor.ClearCenter();
                _autoCenter.Reset();
                _lastAutoCenterPhoneTimestamp = 0;
                _lastAutoCenterTriggeredTicks = 0;
                _hasAutoCenterTransitionTarget = false;
                _autoCenterPhase = AutoCenterPhase.WaitingForStability;
                _autoCenterProgress = 0;
                _hasSample = false;
                YawValueText.Text = "0.0°";
                PitchValueText.Text = "0.0°";
                RollValueText.Text = "0.0°";
                UpdatePosePreview(default, false);
                AppendLog("手机姿态超时，输出已回正");
            }
            if (!_conflictingHeadTrack)
                _freeTrack?.WriteNeutral();
        }
        _wasConnected = phoneConnected;

        if (refreshUi)
        {
            PhoneStatusText.Text = phoneConnected
                ? $"已连接  {_receiver.SampleRate:F0} Hz"
                : "等待手机";
            PhoneStatusText.Foreground = FindBrush(
                phoneConnected ? "PrimaryBrush" : "WarningBrush");
            RateText.Text =
                $"姿态传输率 {_receiver.SampleRate:F1} Hz · FreeTrack 125 Hz";
            var confirmedRate = _receiver.ConfirmedSensorRate;
            SensorRateStatusText.Text = confirmedRate != 0
                ? $"手机已应用 {confirmedRate} Hz"
                : phoneConnected
                    ? "等待手机确认（旧版 APK 不支持）"
                    : $"连接后自动设置 {GetSelectedSensorRate()} Hz";
            SensorRateStatusText.Foreground = FindBrush(
                confirmedRate != 0 ? "PrimaryBrush" : "MutedBrush");
            UpdateAutoCenterStatus(phoneConnected, nowTicks);
            _lastUiRefresh = nowTicks;
        }

        if (Stopwatch.GetElapsedTime(_lastIntegrationCheck)
                .TotalSeconds >= 1)
        {
            _lastIntegrationCheck = nowTicks;
            RefreshIntegrationStatus();
        }
    }

    private void InitializePosePreview()
    {
        var transform = new Transform3DGroup();
        transform.Children.Add(new RotateTransform3D(_previewMount));
        transform.Children.Add(new RotateTransform3D(_previewRoll));
        transform.Children.Add(new RotateTransform3D(_previewPitch));
        transform.Children.Add(new RotateTransform3D(_previewYaw));

        var phone = new Model3DGroup { Transform = transform };
        // A stylized iPhone 16 Pro Max silhouette: tall rounded titanium frame,
        // Dynamic Island on the front, and the distinctive triangular rear cameras.
        phone.Children.Add(CreateRoundedPrism(
            new Point3D(0, 0, 0),
            1.12, 2.34, 0.18, 0.17,
            Color.FromRgb(117, 124, 117), 85));
        phone.Children.Add(CreateRoundedPrism(
            new Point3D(0, 0, 0.105),
            1.045, 2.255, 0.035, 0.145,
            Color.FromRgb(5, 19, 11), 55));
        phone.Children.Add(CreateRoundedPrism(
            new Point3D(0, 0, -0.105),
            1.045, 2.255, 0.035, 0.145,
            Color.FromRgb(37, 53, 42), 48));

        // Front: Dynamic Island and a bright top-facing marker.
        phone.Children.Add(CreateRoundedPrism(
            new Point3D(0, 0.91, 0.137),
            0.33, 0.095, 0.025, 0.047,
            Color.FromRgb(0, 4, 2), 70));
        phone.Children.Add(CreateBox(
            new Point3D(0, 0.64, 0.143),
            new Vector3D(0.32, 0.045, 0.024),
            Color.FromRgb(107, 255, 135), 70, emissive: true));
        phone.Children.Add(CreateBox(
            new Point3D(0, 0.27, 0.143),
            new Vector3D(0.07, 0.70, 0.024),
            Color.FromRgb(107, 255, 135), 55, emissive: true));
        phone.Children.Add(CreateBox(
            new Point3D(0, -0.99, 0.143),
            new Vector3D(0.16, 0.035, 0.024),
            Color.FromRgb(53, 94, 62), 30));

        // Back: raised camera island, three lenses, flash and LiDAR.
        phone.Children.Add(CreateRoundedPrism(
            new Point3D(-0.29, 0.72, -0.143),
            0.49, 0.54, 0.06, 0.105,
            Color.FromRgb(82, 94, 84), 75));
        AddCameraLens(phone, -0.39, 0.84);
        AddCameraLens(phone, -0.39, 0.60);
        AddCameraLens(phone, -0.18, 0.72);
        phone.Children.Add(CreateCylinderZ(
            new Point3D(-0.17, 0.91, -0.185),
            0.040, 0.035, Color.FromRgb(226, 222, 177), 65,
            emissive: true));
        phone.Children.Add(CreateCylinderZ(
            new Point3D(-0.16, 0.53, -0.185),
            0.028, 0.034, Color.FromRgb(7, 16, 11), 50));

        // Side controls make edge-on and flat mounting directions easier to read.
        phone.Children.Add(CreateBox(
            new Point3D(-0.568, 0.47, 0),
            new Vector3D(0.026, 0.25, 0.075),
            Color.FromRgb(154, 159, 153), 90));
        phone.Children.Add(CreateBox(
            new Point3D(-0.568, 0.08, 0),
            new Vector3D(0.026, 0.22, 0.075),
            Color.FromRgb(154, 159, 153), 90));
        phone.Children.Add(CreateBox(
            new Point3D(0.568, 0.45, 0),
            new Vector3D(0.026, 0.32, 0.075),
            Color.FromRgb(154, 159, 153), 90));
        phone.Children.Add(CreateBox(
            new Point3D(0.568, -0.40, 0),
            new Vector3D(0.026, 0.24, 0.075),
            Color.FromRgb(154, 159, 153), 90));
        PoseModelVisual.Content = phone;

        var reference = new Model3DGroup();
        reference.Children.Add(CreateRing(
            1.48, 1.51, -1.12, Color.FromRgb(25, 88, 43)));
        reference.Children.Add(CreateBox(
            new Point3D(0, -1.12, 0),
            new Vector3D(2.65, 0.018, 0.018),
            Color.FromRgb(44, 102, 58), 8, emissive: true));
        reference.Children.Add(CreateBox(
            new Point3D(0, -1.12, 0),
            new Vector3D(0.018, 0.018, 2.65),
            Color.FromRgb(29, 72, 97), 8, emissive: true));
        ReferenceModelVisual.Content = reference;
    }

    private void UpdatePosePreview(Pose pose, bool connected)
    {
        // The raw, centered pose is used here so tuning limits and dead zones do
        // not hide the phone's actual 3D orientation.
        _previewYaw.Angle = pose.Yaw;
        _previewPitch.Angle = -pose.Pitch;
        _previewRoll.Angle = pose.Roll;
        PreviewStatusText.Text = connected
            ? "实时 · 相对中心"
            : "等待姿态";
        PreviewStatusText.Foreground = FindBrush(
            connected ? "PrimaryBrush" : "MutedBrush");
    }

    private void UpdatePreviewMount(MountMode mode)
    {
        if (_previewMountMode == mode)
            return;

        (_previewMount.Axis, _previewMount.Angle) = mode switch
        {
            MountMode.PortraitScreenBackward =>
                (new Vector3D(0, 1, 0), 180),
            MountMode.LandscapeTopLeft =>
                (new Vector3D(0, 0, 1), 90),
            MountMode.LandscapeTopRight =>
                (new Vector3D(0, 0, 1), -90),
            MountMode.PortraitUpsideDown =>
                (new Vector3D(0, 0, 1), 180),
            MountMode.FlatScreenUp =>
                (new Vector3D(1, 0, 0), -90),
            MountMode.FlatScreenDown =>
                (new Vector3D(1, 0, 0), 90),
            _ => (new Vector3D(0, 1, 0), 0)
        };
        _previewMountMode = mode;
    }

    private static GeometryModel3D CreateBox(
        Point3D center,
        Vector3D size,
        Color color,
        double specularPower,
        bool emissive = false)
    {
        var x = size.X / 2;
        var y = size.Y / 2;
        var z = size.Z / 2;
        var points = new Point3DCollection
        {
            new(center.X - x, center.Y - y, center.Z - z),
            new(center.X + x, center.Y - y, center.Z - z),
            new(center.X + x, center.Y + y, center.Z - z),
            new(center.X - x, center.Y + y, center.Z - z),
            new(center.X - x, center.Y - y, center.Z + z),
            new(center.X + x, center.Y - y, center.Z + z),
            new(center.X + x, center.Y + y, center.Z + z),
            new(center.X - x, center.Y + y, center.Z + z)
        };
        var indices = new Int32Collection
        {
            0, 2, 1, 0, 3, 2,
            4, 5, 6, 4, 6, 7,
            0, 4, 7, 0, 7, 3,
            1, 2, 6, 1, 6, 5,
            3, 7, 6, 3, 6, 2,
            0, 1, 5, 0, 5, 4
        };
        var mesh = new MeshGeometry3D
        {
            Positions = points,
            TriangleIndices = indices
        };
        var brush = new SolidColorBrush(color);
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(brush));
        material.Children.Add(new SpecularMaterial(
            new SolidColorBrush(Color.FromArgb(150, 230, 255, 235)),
            specularPower));
        if (emissive)
            material.Children.Add(new EmissiveMaterial(
                new SolidColorBrush(Color.FromArgb(95, color.R, color.G, color.B))));
        return new GeometryModel3D(mesh, material)
        {
            BackMaterial = material
        };
    }

    private static GeometryModel3D CreateRoundedPrism(
        Point3D center,
        double width,
        double height,
        double depth,
        double radius,
        Color color,
        double specularPower,
        bool emissive = false)
    {
        const int cornerSegments = 5;
        var halfWidth = width / 2;
        var halfHeight = height / 2;
        radius = Math.Clamp(
            radius, 0.001, Math.Min(halfWidth, halfHeight));
        var boundary = new List<(double X, double Y)>();
        var corners = new[]
        {
            (X: halfWidth - radius, Y: -halfHeight + radius, Start: -90d),
            (X: halfWidth - radius, Y: halfHeight - radius, Start: 0d),
            (X: -halfWidth + radius, Y: halfHeight - radius, Start: 90d),
            (X: -halfWidth + radius, Y: -halfHeight + radius, Start: 180d)
        };
        foreach (var corner in corners)
        {
            for (var step = 0; step <= cornerSegments; step++)
            {
                var angle = (corner.Start + 90d * step / cornerSegments)
                            * Math.PI / 180d;
                boundary.Add((
                    corner.X + radius * Math.Cos(angle),
                    corner.Y + radius * Math.Sin(angle)));
            }
        }

        var positions = new Point3DCollection();
        var frontZ = center.Z + depth / 2;
        var backZ = center.Z - depth / 2;
        foreach (var point in boundary)
            positions.Add(new Point3D(
                center.X + point.X, center.Y + point.Y, frontZ));
        foreach (var point in boundary)
            positions.Add(new Point3D(
                center.X + point.X, center.Y + point.Y, backZ));
        var frontCenter = positions.Count;
        positions.Add(new Point3D(center.X, center.Y, frontZ));
        var backCenter = positions.Count;
        positions.Add(new Point3D(center.X, center.Y, backZ));

        var indices = new Int32Collection();
        var count = boundary.Count;
        for (var i = 0; i < count; i++)
        {
            var next = (i + 1) % count;
            indices.Add(frontCenter);
            indices.Add(i);
            indices.Add(next);
            indices.Add(backCenter);
            indices.Add(count + next);
            indices.Add(count + i);

            indices.Add(i);
            indices.Add(count + i);
            indices.Add(count + next);
            indices.Add(i);
            indices.Add(count + next);
            indices.Add(next);
        }

        var material = CreateMaterial(color, specularPower, emissive);
        return new GeometryModel3D(
            new MeshGeometry3D
            {
                Positions = positions,
                TriangleIndices = indices
            },
            material)
        {
            BackMaterial = material
        };
    }

    private static GeometryModel3D CreateCylinderZ(
        Point3D center,
        double radius,
        double depth,
        Color color,
        double specularPower,
        bool emissive = false)
    {
        const int segments = 24;
        var positions = new Point3DCollection();
        var frontZ = center.Z + depth / 2;
        var backZ = center.Z - depth / 2;
        for (var i = 0; i < segments; i++)
        {
            var angle = i * Math.PI * 2 / segments;
            var x = center.X + radius * Math.Cos(angle);
            var y = center.Y + radius * Math.Sin(angle);
            positions.Add(new Point3D(x, y, frontZ));
            positions.Add(new Point3D(x, y, backZ));
        }
        var frontCenter = positions.Count;
        positions.Add(new Point3D(center.X, center.Y, frontZ));
        var backCenter = positions.Count;
        positions.Add(new Point3D(center.X, center.Y, backZ));

        var indices = new Int32Collection();
        for (var i = 0; i < segments; i++)
        {
            var next = (i + 1) % segments;
            var front = i * 2;
            var back = front + 1;
            var nextFront = next * 2;
            var nextBack = nextFront + 1;
            indices.Add(frontCenter);
            indices.Add(front);
            indices.Add(nextFront);
            indices.Add(backCenter);
            indices.Add(nextBack);
            indices.Add(back);
            indices.Add(front);
            indices.Add(back);
            indices.Add(nextBack);
            indices.Add(front);
            indices.Add(nextBack);
            indices.Add(nextFront);
        }

        var material = CreateMaterial(color, specularPower, emissive);
        return new GeometryModel3D(
            new MeshGeometry3D
            {
                Positions = positions,
                TriangleIndices = indices
            },
            material)
        {
            BackMaterial = material
        };
    }

    private static void AddCameraLens(
        Model3DGroup phone, double x, double y)
    {
        phone.Children.Add(CreateCylinderZ(
            new Point3D(x, y, -0.190),
            0.113, 0.055, Color.FromRgb(11, 17, 13), 90));
        phone.Children.Add(CreateCylinderZ(
            new Point3D(x, y, -0.222),
            0.073, 0.022, Color.FromRgb(25, 54, 67), 110,
            emissive: true));
        phone.Children.Add(CreateCylinderZ(
            new Point3D(x - 0.018, y + 0.018, -0.237),
            0.023, 0.008, Color.FromRgb(103, 145, 158), 120,
            emissive: true));
    }

    private static Material CreateMaterial(
        Color color, double specularPower, bool emissive)
    {
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(
            new SolidColorBrush(color)));
        material.Children.Add(new SpecularMaterial(
            new SolidColorBrush(Color.FromArgb(150, 230, 255, 235)),
            specularPower));
        if (emissive)
        {
            material.Children.Add(new EmissiveMaterial(
                new SolidColorBrush(
                    Color.FromArgb(95, color.R, color.G, color.B))));
        }
        return material;
    }

    private static GeometryModel3D CreateRing(
        double innerRadius,
        double outerRadius,
        double y,
        Color color)
    {
        const int segments = 72;
        var positions = new Point3DCollection();
        var indices = new Int32Collection();
        for (var i = 0; i <= segments; i++)
        {
            var angle = i * Math.PI * 2 / segments;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            positions.Add(new Point3D(innerRadius * cos, y, innerRadius * sin));
            positions.Add(new Point3D(outerRadius * cos, y, outerRadius * sin));
            if (i == segments)
                continue;
            var start = i * 2;
            indices.Add(start);
            indices.Add(start + 1);
            indices.Add(start + 3);
            indices.Add(start);
            indices.Add(start + 3);
            indices.Add(start + 2);
        }
        var mesh = new MeshGeometry3D
        {
            Positions = positions,
            TriangleIndices = indices
        };
        var material = new EmissiveMaterial(new SolidColorBrush(color));
        return new GeometryModel3D(mesh, material)
        {
            BackMaterial = material
        };
    }

    private void ApplyControls()
    {
        _processor.Sensitivity = SensitivitySlider.Value / 100.0;
        _processor.Smoothing = SmoothingSlider.Value / 100.0;
        _processor.DeadZoneDegrees = DeadZoneSlider.Value;
        _processor.MountMode = (MountMode)Math.Clamp(
            MountModeCombo.SelectedIndex, 0, MountModeNames.Length - 1);
        _processor.InvertYaw = InvertYawCheck.IsChecked == true;
        _processor.InvertPitch = InvertPitchCheck.IsChecked == true;
        _processor.InvertRoll = InvertRollCheck.IsChecked == true;
        _autoCenter.Enabled = AutoCenterCheck.IsChecked == true;
        _autoCenter.HoldSeconds = AutoCenterHoldSlider.Value;
        _autoCenter.HoldSeconds = AutoCenterHoldSlider.Value;
    }

    private void Center()
    {
        if (_hasSample && _receiver.IsConnected)
        {
            _processor.Center(_lastSample.Quaternion);
            ResetAutoCenterAfterManualCenter();
            AppendLog("已居中");
        }
        else
        {
            Interlocked.Exchange(ref _centerPending, 1);
            AppendLog("将在首个姿态样本到达时居中");
        }
    }

    private void CenterButton_OnClick(object sender, RoutedEventArgs e) =>
        Center();

    private async void ConnectUsbButton_OnClick(
        object sender, RoutedEventArgs e)
    {
        AppendLog("正在建立 USB 姿态通道…");
        var result = await _adb.ConnectUsbAsync();
        AppendLog(result.Message);
        if (!result.Success)
        {
            MessageBox.Show(this, result.Message, "USB 连接",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void InstallPhoneButton_OnClick(
        object sender, RoutedEventArgs e)
    {
        var apk = FindApk();
        AppendLog($"正在安装：{apk}");
        var result = await _adb.InstallApkAsync(apk);
        AppendLog(result.Message);
        MessageBox.Show(this, result.Message, "手机端安装",
            MessageBoxButton.OK,
            result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void ScrcpyButton_OnClick(object sender, RoutedEventArgs e) =>
        _adb.OpenScrcpy();

    private void WifiEnabledCheck_OnChanged(
        object sender, RoutedEventArgs e)
    {
        if (!_initialized)
            return;

        var enabled = WifiEnabledCheck.IsChecked == true;
        _receiver.Restart(enabled);
        _processor.ClearCenter();
        _autoCenter.Reset();
        _lastAutoCenterPhoneTimestamp = 0;
        _lastAutoCenterTriggeredTicks = 0;
        _hasAutoCenterTransitionTarget = false;
        _autoCenterPhase = AutoCenterPhase.WaitingForStability;
        _hasSample = false;
        WifiInfoText.Foreground = FindBrush(
            enabled ? "PrimaryBrush" : "MutedBrush");
        AppendLog(enabled
            ? $"Wi-Fi 已开启：{GetLanAddress()}:4242，配对码 {_receiver.PairingCode}"
            : "Wi-Fi 已关闭，仅接受 USB 连接");
        SaveSettings();
    }

    private void MountModeCombo_OnSelectionChanged(
        object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var mode = (MountMode)Math.Clamp(
            MountModeCombo.SelectedIndex, 0, MountModeNames.Length - 1);
        UpdatePreviewMount(mode);
        if (!_initialized)
            return;

        _processor.YawCalibrationGain = 1;
        _processor.PitchCalibrationGain = 1;
        _settings.HasRangeCalibration = false;
        CalibrationStatusText.Text =
            "范围校准：安装方向已改变，请重新校准";
        Center();
    }

    private void SensorRateCombo_OnSelectionChanged(
        object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_initialized || SensorRateCombo.SelectedIndex < 0)
            return;

        var rate = GetSelectedSensorRate();
        var sent = _receiver.SetSensorRate(rate);
        AppendLog(sent
            ? $"已向手机下发采样率：{rate} Hz"
            : $"采样率设为 {rate} Hz，将在手机连接后自动下发");
        SaveSettings();
    }

    private void AutoCenterCheck_OnChanged(
        object sender, RoutedEventArgs e)
    {
        if (!_initialized)
            return;

        _autoCenter.Enabled = AutoCenterCheck.IsChecked == true;
        if (!_autoCenter.Enabled && _processor.IsCenterTransitioning)
            _processor.CancelSmoothCenter(Stopwatch.GetTimestamp());
        _autoCenter.Reset();
        _lastAutoCenterPhoneTimestamp = 0;
        _lastAutoCenterTriggeredTicks = 0;
        _hasAutoCenterTransitionTarget = false;
        _autoCenterPhase = _autoCenter.Enabled
            ? AutoCenterPhase.WaitingForStability
            : AutoCenterPhase.Disabled;
        _autoCenterProgress = 0;
        AppendLog(_autoCenter.Enabled
            ? $"自动专注点已开启：稳定 {_autoCenter.HoldSeconds:F1} 秒后自动居中"
            : "自动专注点已关闭");
        SaveSettings();
    }

    private int GetSelectedSensorRate() =>
        SensorRateCombo.SelectedIndex switch
        {
            0 => 50,
            2 => 200,
            _ => 100
        };

    private void ResetAutoCenterAfterManualCenter()
    {
        if (_hasSample)
            _autoCenter.MarkCentered(_lastSample.Quaternion);
        else
            _autoCenter.Reset();
        _lastAutoCenterPhoneTimestamp = 0;
        _lastAutoCenterTriggeredTicks = 0;
        _hasAutoCenterTransitionTarget = false;
        _autoCenterPhase = AutoCenterPhase.WaitingForMovement;
        _autoCenterProgress = 0;
    }

    private void UpdateAutoCenterStatus(
        bool phoneConnected, long nowTicks)
    {
        if (AutoCenterCheck.IsChecked != true)
        {
            AutoCenterStatusText.Foreground = FindBrush("MutedBrush");
            AutoCenterStatusText.Text = "自动专注：已关闭";
            return;
        }
        if (!phoneConnected)
        {
            AutoCenterStatusText.Foreground = FindBrush("MutedBrush");
            AutoCenterStatusText.Text = "自动专注：等待手机姿态";
            return;
        }
        if (_autoCenterPaused)
        {
            AutoCenterStatusText.Foreground = FindBrush("MutedBrush");
            AutoCenterStatusText.Text = "自动专注：范围校准期间暂停";
            return;
        }
        if (_processor.IsCenterTransitioning)
        {
            AutoCenterStatusText.Text = "自动专注：无感校正中（移动即暂停）";
            AutoCenterStatusText.Foreground = FindBrush("PrimaryBrush");
            return;
        }
        if (_lastAutoCenterTriggeredTicks != 0 &&
            Stopwatch.GetElapsedTime(
                _lastAutoCenterTriggeredTicks, nowTicks).TotalSeconds < 1.5)
        {
            AutoCenterStatusText.Text = "自动专注：无感校正完成";
            AutoCenterStatusText.Foreground = FindBrush("PrimaryBrush");
            return;
        }

        AutoCenterStatusText.Foreground = FindBrush("MutedBrush");
        AutoCenterStatusText.Text = _autoCenterPhase switch
        {
            AutoCenterPhase.Stabilizing =>
                $"自动专注：保持稳定 " +
                $"{_autoCenterProgress * _autoCenter.HoldSeconds:F1} / " +
                $"{_autoCenter.HoldSeconds:F1} 秒",
            AutoCenterPhase.WaitingForMovement =>
                "自动专注：已居中，移动后重新待命",
            AutoCenterPhase.WaitingForStability =>
                "自动专注：保持任意姿态即可设置新专注点",
            AutoCenterPhase.Triggered =>
                "自动专注：已按稳定姿态中心居中",
            _ => "自动专注：等待手机姿态"
        };
    }

    private static double QuaternionAngularDistanceDegrees(
        QuaternionD a, QuaternionD b)
    {
        a = a.Normalized();
        b = b.Normalized();
        var dot = Math.Abs(
            a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z);
        return 2 * Math.Acos(Math.Clamp(dot, 0, 1)) * 180 / Math.PI;
    }

    private void TuningSlider_OnValueChanged(
        object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SensitivityValueText is not null &&
            AutoCenterHoldValueText is not null)
            UpdateTuningLabels();
    }

    private void UpdateTuningLabels()
    {
        SensitivityValueText.Text = $"{SensitivitySlider.Value:F0}%";
        SmoothingValueText.Text = $"{SmoothingSlider.Value:F0}";
        DeadZoneValueText.Text = $"{DeadZoneSlider.Value:F1}";
        AutoCenterHoldValueText.Text =
            $"{AutoCenterHoldSlider.Value:F1} s";
    }

    private void CalibrationButton_OnClick(
        object sender, RoutedEventArgs e)
    {
        var window = CreateCalibrationWindow();
        if (_processor.IsCenterTransitioning)
            _processor.CancelSmoothCenter(Stopwatch.GetTimestamp());
        _hasAutoCenterTransitionTarget = false;
        _autoCenterPaused = true;
        _autoCenter.Reset();
        bool accepted;
        try
        {
            accepted = window.ShowDialog() == true &&
                       window.Result is not null;
        }
        finally
        {
            _autoCenterPaused = false;
            ResetAutoCenterAfterManualCenter();
        }

        if (!accepted || window.Result is null)
            return;

        var result = window.Result;
        InvertYawCheck.IsChecked = result.InvertYaw;
        InvertPitchCheck.IsChecked = result.InvertPitch;
        _processor.YawCalibrationGain = result.YawGain;
        _processor.PitchCalibrationGain = result.PitchGain;
        _settings.HasRangeCalibration = true;
        SensitivitySlider.Value = 100;
        CalibrationStatusText.Text =
            $"范围校准：Yaw ×{result.YawGain:F2}，" +
            $"Pitch ×{result.PitchGain:F2}";
        AppendLog("范围校准完成，整体灵敏度已设为 100%");
        SaveSettings();
        Center();
    }

    private CalibrationWindow CreateCalibrationWindow()
    {
        QuaternionD? GetCurrentQuaternion() =>
            _receiver.IsConnected &&
            _receiver.TryGetLatest(out var sample)
                ? sample.Quaternion
                : null;

        return new CalibrationWindow(
            GetCurrentQuaternion,
            quaternion => _processor.Center(quaternion),
            quaternion => _processor.GetUnshapedPose(quaternion))
        {
            Owner = this
        };
    }

    private void RefreshIntegrationStatus()
    {
        var status = GameIntegration.Inspect();
        _conflictingHeadTrack = status.ConflictingHeadTrackRunning;
        if (!_conflictingHeadTrack && _freeTrack is null)
        {
            try
            {
                _freeTrack = new FreeTrackOutput();
                AppendLog("FreeTrack 共享内存已启动");
            }
            catch (Exception ex)
            {
                AppendLog($"FreeTrack 启动失败：{ex.Message}");
            }
        }

        var registered =
            status.FreeTrackRegistered || status.NpClientRegistered;
        ProtocolStatusText.Text = registered
            ? "已注册 FreeTrack / NPClient"
            : "未找到游戏接口 DLL";
        ProtocolStatusText.Foreground =
            FindBrush(registered ? "PrimaryBrush" : "DangerBrush");

        var gameId = _freeTrack?.GameId ?? 0;
        var gameReading = gameId != 0;
        GameStatusText.Text = status.Ets2Running
            ? gameReading
                ? $"ETS2 正在读取（ID {gameId}）"
                : "ETS2 已运行，等待读取"
            : "ETS2 未运行";
        GameStatusText.Foreground =
            FindBrush(gameReading ? "PrimaryBrush" : "MutedBrush");

        WarningText.Text = status.ConflictingHeadTrackRunning
            ? "⚠ 检测到原 HeadTrack 正在运行。请关闭它，否则两个程序会同时写入姿态。"
            : "建议顺序：连接手机 → 居中 → 启动 ETS2。安装方向不符时先选择正确方向，再做范围校准。";
    }

    private void LoadSettings()
    {
        WifiEnabledCheck.IsChecked = _settings.WifiEnabled;
        WifiInfoText.Foreground = FindBrush(
            _settings.WifiEnabled ? "PrimaryBrush" : "MutedBrush");
        MountModeCombo.SelectedIndex = Math.Clamp(
            _settings.MountMode, 0, MountModeNames.Length - 1);
        SensorRateCombo.SelectedIndex = _settings.SensorRateHz switch
        {
            <= 50 => 0,
            >= 200 => 2,
            _ => 1
        };
        SensitivitySlider.Value = Math.Clamp(
            (double)_settings.Sensitivity,
            SensitivitySlider.Minimum, SensitivitySlider.Maximum);
        SmoothingSlider.Value = Math.Clamp(
            (double)_settings.Smoothing,
            SmoothingSlider.Minimum, SmoothingSlider.Maximum);
        DeadZoneSlider.Value = Math.Clamp(
            (double)_settings.DeadZone,
            DeadZoneSlider.Minimum, DeadZoneSlider.Maximum);
        InvertYawCheck.IsChecked = _settings.InvertYaw;
        InvertPitchCheck.IsChecked = _settings.InvertPitch;
        InvertRollCheck.IsChecked = _settings.InvertRoll;
        AutoCenterCheck.IsChecked = _settings.AutoCenterEnabled;
        AutoCenterHoldSlider.Value = Math.Clamp(
            (double)_settings.AutoCenterHoldSeconds,
            AutoCenterHoldSlider.Minimum,
            AutoCenterHoldSlider.Maximum);
        _processor.YawCalibrationGain =
            _settings.HasRangeCalibration
                ? _settings.YawCalibrationGain
                : 1;
        _processor.PitchCalibrationGain =
            _settings.HasRangeCalibration
                ? _settings.PitchCalibrationGain
                : 1;
        if (_settings.HasRangeCalibration)
        {
            CalibrationStatusText.Text =
                $"范围校准：Yaw ×{_settings.YawCalibrationGain:F2}，" +
                $"Pitch ×{_settings.PitchCalibrationGain:F2}";
        }
    }

    private void SaveSettings()
    {
        _settings.WifiEnabled = WifiEnabledCheck.IsChecked == true;
        _settings.MountMode = MountModeCombo.SelectedIndex;
        _settings.SensorRateHz = GetSelectedSensorRate();
        _settings.Sensitivity = (decimal)SensitivitySlider.Value;
        _settings.Smoothing = (decimal)SmoothingSlider.Value;
        _settings.DeadZone = (decimal)DeadZoneSlider.Value;
        _settings.InvertYaw = InvertYawCheck.IsChecked == true;
        _settings.InvertPitch = InvertPitchCheck.IsChecked == true;
        _settings.InvertRoll = InvertRollCheck.IsChecked == true;
        _settings.AutoCenterEnabled = AutoCenterCheck.IsChecked == true;
        _settings.AutoCenterHoldSeconds =
            (decimal)AutoCenterHoldSlider.Value;
        _settings.YawCalibrationGain = _processor.YawCalibrationGain;
        _settings.PitchCalibrationGain = _processor.PitchCalibrationGain;
        _settings.Save();
    }

    private void AppendLog(string message)
    {
        LogBox.AppendText(
            $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    private string FindApk()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "EtHeadTrack.apk"),
            Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "EtHeadTrack.apk")),
            Path.Combine(
                Directory.GetCurrentDirectory(), "android", "app", "build",
                "outputs", "apk", "debug", "app-debug.apk")
        };
        var parent = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && parent is not null; depth++)
        {
            candidates.Add(Path.Combine(
                parent.FullName, "android", "app", "build", "outputs",
                "apk", "debug", "app-debug.apk"));
            parent = parent.Parent;
        }
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    private Brush FindBrush(string key) =>
        (Brush)FindResource(key);

    private static string GetLanAddress()
    {
        try
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter =>
                    adapter.OperationalStatus == OperationalStatus.Up &&
                    adapter.NetworkInterfaceType is
                        NetworkInterfaceType.Ethernet or
                        NetworkInterfaceType.Wireless80211)
                .Where(adapter =>
                    !adapter.Name.Contains("virtual",
                        StringComparison.OrdinalIgnoreCase) &&
                    !adapter.Name.Contains("meta",
                        StringComparison.OrdinalIgnoreCase) &&
                    !adapter.Name.Contains("optun",
                        StringComparison.OrdinalIgnoreCase))
                .Where(adapter => adapter.GetIPProperties().GatewayAddresses
                    .Any(gateway =>
                        gateway.Address.AddressFamily ==
                            AddressFamily.InterNetwork &&
                        !gateway.Address.Equals(IPAddress.Any)))
                .SelectMany(adapter =>
                    adapter.GetIPProperties().UnicastAddresses)
                .Select(unicast => unicast.Address)
                .Where(address =>
                    address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address) &&
                    !address.ToString().StartsWith("169.254."))
                .ToList();
            var preferred = addresses.FirstOrDefault(address =>
                address.ToString().StartsWith("192.168.") ||
                address.ToString().StartsWith("10.") ||
                address.GetAddressBytes() is
                    [172, >= 16 and <= 31, _, _]);
            return (preferred ?? addresses.FirstOrDefault())?.ToString()
                   ?? "未找到局域网 IP";
        }
        catch
        {
            return "未找到局域网 IP";
        }
    }

    private IntPtr WindowProc(
        IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            Center();
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(
        IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);
}
