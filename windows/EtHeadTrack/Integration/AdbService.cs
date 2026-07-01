using System.Diagnostics;

namespace EtHeadTrack.Integration;

internal sealed record AdbResult(int ExitCode, string Output, string Error)
{
    public bool Success => ExitCode == 0;
    public string Combined => string.Join(
        Environment.NewLine,
        new[] { Output.Trim(), Error.Trim() }.Where(x => x.Length > 0));
}

internal sealed class AdbService
{
    public string? AdbPath { get; }
    public string? ScrcpyPath { get; }

    public AdbService()
    {
        AdbPath = FindAdb();
        ScrcpyPath = AdbPath is null
            ? null
            : Path.Combine(Path.GetDirectoryName(AdbPath)!, "scrcpy.exe");
        if (!File.Exists(ScrcpyPath))
            ScrcpyPath = null;
    }

    public async Task<(bool Success, string Message)> ConnectUsbAsync()
    {
        if (AdbPath is null)
            return (false,
                "未找到 adb.exe；请安装 Android Platform Tools，" +
                "或将完整 scrcpy/platform-tools 目录加入 PATH");

        var devices = await RunAsync("devices");
        if (!devices.Success)
            return (false, devices.Combined);

        var serials = devices.Output.Split(
                new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(line => line.Split('\t', ' '))
            .Where(parts => parts.Length >= 2 && parts[1] == "device")
            .Select(parts => parts[0])
            .ToList();

        if (serials.Count == 0)
            return (false, "没有已授权的 USB 手机。请解锁手机并允许 USB 调试。");

        var serial = serials[0];
        var reverse = await RunAsync(
            $"-s {Quote(serial)} reverse tcp:4242 tcp:4242");
        if (!reverse.Success)
            return (false, $"ADB reverse 失败：{reverse.Combined}");

        var launch = await RunAsync(
            $"-s {Quote(serial)} shell am start -n " +
            "com.codex.etstracker/.MainActivity");
        if (!launch.Success)
            return (false, "USB 通道已建立，但手机端尚未安装。请先点击“安装/更新手机端”。");

        return (true, $"已连接 {serial}，USB 姿态通道就绪");
    }

    public async Task<(bool Success, string Message)> InstallApkAsync(string apkPath)
    {
        if (AdbPath is null)
            return (false, "未找到 adb.exe");
        if (!File.Exists(apkPath))
            return (false, $"未找到 APK：{apkPath}");

        var result = await RunAsync($"install -r {Quote(apkPath)}");
        return result.Success
            ? (true, "手机端安装完成")
            : (false, $"安装失败：{result.Combined}");
    }

    public void OpenScrcpy()
    {
        if (ScrcpyPath is null)
            return;
        Process.Start(new ProcessStartInfo
        {
            FileName = ScrcpyPath,
            Arguments = "--stay-awake",
            WorkingDirectory = Path.GetDirectoryName(ScrcpyPath)!,
            UseShellExecute = true
        });
    }

    private async Task<AdbResult> RunAsync(string arguments)
    {
        if (AdbPath is null)
            return new AdbResult(-1, "", "adb.exe 不存在");

        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(psi)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new AdbResult(
            process.ExitCode, await outputTask, await errorTask);
    }

    private static string? FindAdb()
    {
        var candidates = new[]
        {
            @"D:\scrcpy-win64-v3.3.3\adb.exe",
            Path.Combine(AppContext.BaseDirectory, "adb.exe"),
            Environment.GetEnvironmentVariable("SCRCPY_HOME") is
                { Length: > 0 } scrcpyHome
                ? Path.Combine(scrcpyHome, "adb.exe")
                : "",
            Environment.GetEnvironmentVariable("ANDROID_HOME") is { Length: > 0 } home
                ? Path.Combine(home, "platform-tools", "adb.exe")
                : "",
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Android", "Sdk", "platform-tools", "adb.exe"),
            @"E:\platform-tools\adb.exe"
        };

        var direct = candidates.FirstOrDefault(File.Exists);
        if (direct is not null)
            return direct;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        return path.Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder.Trim(), "adb.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static string Quote(string value) =>
        "\"" + value.Replace("\"", "\\\"") + "\"";
}
