using System.Text.Json;

namespace EtHeadTrack;

internal sealed class AppSettings
{
    public bool WifiEnabled { get; set; }
    public int MountMode { get; set; }
    public int SensorRateHz { get; set; } = 100;
    public decimal Sensitivity { get; set; } = 150;
    public decimal Smoothing { get; set; } = 35;
    public decimal DeadZone { get; set; } = 0.3m;
    public bool InvertYaw { get; set; }
    public bool InvertPitch { get; set; }
    public bool InvertRoll { get; set; }
    public bool AutoCenterEnabled { get; set; } = true;
    public decimal AutoCenterHoldSeconds { get; set; } = 3.0m;
    public bool HasRangeCalibration { get; set; }
    public double YawCalibrationGain { get; set; } = 1;
    public double PitchCalibrationGain { get; set; } = 1;

    private static string SettingsPath
        => Path.Combine(
            AppContext.BaseDirectory, "EtHeadTrack.settings.json");

    private static string LegacySettingsPath
        => Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "EtHeadTrack", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = File.Exists(SettingsPath)
                ? SettingsPath
                : LegacySettingsPath;
            if (!File.Exists(path))
                return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(
                       File.ReadAllText(path))
                   ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(
                SettingsPath,
                JsonSerializer.Serialize(this,
                    new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Settings persistence is optional; tracking must continue.
        }
    }
}
