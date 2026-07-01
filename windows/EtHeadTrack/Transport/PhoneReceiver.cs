using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace EtHeadTrack.Transport;

using Tracking;

internal readonly record struct PhoneSample(
    QuaternionD Quaternion,
    long PhoneTimestamp,
    long ReceivedAtTicks);

internal sealed class PhoneReceiver : IDisposable
{
    private readonly object _sync = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private PhoneSample _latest;
    private bool _hasSample;
    private int _samplesThisWindow;
    private long _rateWindowTicks;
    private double _sampleRate;
    private string _peer = "";
    private StreamWriter? _commandWriter;
    private string _commandEndpoint = "";
    private int _requestedSensorRate = 100;
    private int _confirmedSensorRate;
    private readonly SemaphoreSlim _commandWriteLock = new(1, 1);

    public string PairingCode { get; } = LoadOrCreatePairingCode();
    public event Action<string>? Log;
    public event Action? CenterRequested;
    public event Action<int>? SensorRateConfirmed;

    public bool IsRunning => _cts is not null;

    public bool IsConnected
    {
        get
        {
            lock (_sync)
                return _hasSample &&
                       Stopwatch.GetElapsedTime(_latest.ReceivedAtTicks).TotalSeconds < 1.2;
        }
    }

    public double SampleRate
    {
        get { lock (_sync) return _sampleRate; }
    }

    public string Peer
    {
        get { lock (_sync) return _peer; }
    }

    public int RequestedSensorRate
    {
        get { lock (_sync) return _requestedSensorRate; }
    }

    public int ConfirmedSensorRate
    {
        get { lock (_sync) return _confirmedSensorRate; }
    }

    public bool SetSensorRate(int rate)
    {
        if (rate is not (50 or 100 or 200))
            throw new ArgumentOutOfRangeException(nameof(rate));

        StreamWriter? writer;
        lock (_sync)
        {
            _requestedSensorRate = rate;
            _confirmedSensorRate = 0;
            writer = _commandWriter;
        }
        if (writer is not null)
            _ = SendSensorRateAsync(writer, rate);
        return writer is not null;
    }

    public void Start(bool allowLan = false)
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(
            allowLan ? IPAddress.Any : IPAddress.Loopback, 4242);
        try
        {
            _listener.Start();
        }
        catch (SocketException ex)
        {
            _cts.Dispose();
            _cts = null;
            _listener.Stop();
            _listener = null;
            Log?.Invoke($"无法监听 4242 端口：{ex.Message}");
            return;
        }
        _ = AcceptLoopAsync(_listener, _cts.Token);
        Log?.Invoke(allowLan
            ? "姿态接收器已启动：USB + 局域网 0.0.0.0:4242"
            : "姿态接收器已启动：仅 USB 127.0.0.1:4242");
    }

    public void Restart(bool allowLan)
    {
        Stop();
        Start(allowLan);
    }

    public bool TryGetLatest(out PhoneSample sample)
    {
        lock (_sync)
        {
            sample = _latest;
            return _hasSample;
        }
    }

    private async Task AcceptLoopAsync(
        TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(token);
                _ = HandleClientAsync(client, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"接收器错误：{ex.Message}");
                await Task.Delay(500, token);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        var endpoint = client.Client.RemoteEndPoint?.ToString() ?? "Android";
        var remoteAddress =
            (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        var authorized = remoteAddress is not null &&
                         IPAddress.IsLoopback(remoteAddress);

        try
        {
            client.NoDelay = true;
            using (client)
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(
                       stream, System.Text.Encoding.ASCII,
                       false, 1024, leaveOpen: true))
            using (var writer = new StreamWriter(
                       stream, System.Text.Encoding.ASCII,
                       1024, leaveOpen: true) { AutoFlush = true })
            {
                if (authorized)
                    ActivateCommandChannel(writer, endpoint);
                while (!token.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(token);
                    if (line is null)
                        break;

                    if (!authorized)
                    {
                        if (line == $"H {PairingCode}")
                        {
                            authorized = true;
                            lock (_sync)
                            {
                                _peer = endpoint;
                                _samplesThisWindow = 0;
                                _rateWindowTicks = Stopwatch.GetTimestamp();
                            }
                            Log?.Invoke($"Wi-Fi 手机已配对：{endpoint}");
                            ActivateCommandChannel(writer, endpoint);
                            continue;
                        }

                        Log?.Invoke($"拒绝未配对的局域网连接：{endpoint}");
                        break;
                    }

                    if (Peer != endpoint)
                    {
                        lock (_sync)
                        {
                            _peer = endpoint;
                            _samplesThisWindow = 0;
                            _rateWindowTicks = Stopwatch.GetTimestamp();
                        }
                        Log?.Invoke($"USB 手机已连接：{endpoint}");
                    }
                    ParseLine(line);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke($"手机连接中断：{ex.Message}");
        }
        finally
        {
            lock (_sync)
            {
                if (_peer == endpoint)
                    _peer = "";
                if (_commandEndpoint == endpoint)
                {
                    _commandWriter = null;
                    _commandEndpoint = "";
                    _confirmedSensorRate = 0;
                }
            }
            Log?.Invoke("手机已断开，等待自动重连");
        }
    }

    private void ActivateCommandChannel(
        StreamWriter writer, string endpoint)
    {
        int rate;
        lock (_sync)
        {
            _commandWriter = writer;
            _commandEndpoint = endpoint;
            _confirmedSensorRate = 0;
            rate = _requestedSensorRate;
        }
        _ = SendSensorRateAsync(writer, rate);
    }

    private async Task SendSensorRateAsync(
        StreamWriter writer, int rate)
    {
        await _commandWriteLock.WaitAsync();
        try
        {
            await writer.WriteLineAsync(
                $"R {rate.ToString(CultureInfo.InvariantCulture)}");
            await writer.FlushAsync();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            _commandWriteLock.Release();
        }
    }

    private void ParseLine(string line)
    {
        if (line == "C")
        {
            CenterRequested?.Invoke();
            return;
        }

        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is ["A", "R", var confirmed] &&
            int.TryParse(confirmed, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var confirmedRate) &&
            confirmedRate is 50 or 100 or 200)
        {
            lock (_sync)
                _confirmedSensorRate = confirmedRate;
            SensorRateConfirmed?.Invoke(confirmedRate);
            return;
        }
        if (fields.Length != 6 || fields[0] != "Q")
            return;

        if (!long.TryParse(fields[1], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var phoneTimestamp) ||
            !double.TryParse(fields[2], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var w) ||
            !double.TryParse(fields[3], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(fields[4], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var y) ||
            !double.TryParse(fields[5], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var z))
            return;

        var now = Stopwatch.GetTimestamp();
        var q = new QuaternionD(w, x, y, z).Normalized();
        lock (_sync)
        {
            _latest = new PhoneSample(q, phoneTimestamp, now);
            _hasSample = true;
            _samplesThisWindow++;

            var elapsed = Stopwatch.GetElapsedTime(_rateWindowTicks, now);
            if (elapsed.TotalSeconds >= 0.5)
            {
                _sampleRate = _samplesThisWindow / elapsed.TotalSeconds;
                _samplesThisWindow = 0;
                _rateWindowTicks = now;
            }
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private void Stop()
    {
        var cts = _cts;
        _cts = null;
        cts?.Cancel();
        _listener?.Stop();
        _listener = null;
        lock (_sync)
        {
            _peer = "";
            _hasSample = false;
            _sampleRate = 0;
            _commandWriter = null;
            _commandEndpoint = "";
            _confirmedSensorRate = 0;
        }
        cts?.Dispose();
    }

    private static string LoadOrCreatePairingCode()
    {
        try
        {
            var path = Path.Combine(
                AppContext.BaseDirectory, "pairing-code.txt");
            var legacyPath = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "EtHeadTrack", "pairing-code.txt");
            var source = File.Exists(path) ? path : legacyPath;
            if (File.Exists(source))
            {
                var existing = File.ReadAllText(source).Trim();
                if (existing.Length == 6 && existing.All(char.IsDigit))
                {
                    if (source != path)
                        File.WriteAllText(path, existing);
                    return existing;
                }
            }

            var generated =
                RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            File.WriteAllText(path, generated);
            return generated;
        }
        catch
        {
            return "424242";
        }
    }
}
