using System.IO.MemoryMappedFiles;

namespace EtHeadTrack.Output;

internal sealed class FreeTrackOutput : IDisposable
{
    private const int HeapSize = 108;
    private const int GameIdOffset = 92;
    private const int TableOffset = 96;
    private const int GameId2Offset = 104;

    private readonly Mutex _mutex;
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private int _lastGameId = int.MinValue;

    public FreeTrackOutput(
        string mappingName = "FT_SharedMem",
        string mutexName = "FT_Mutext")
    {
        _mutex = new Mutex(false, mutexName);
        _mapping = MemoryMappedFile.CreateOrOpen(
            mappingName, HeapSize, MemoryMappedFileAccess.ReadWrite);
        _view = _mapping.CreateViewAccessor(
            0, HeapSize, MemoryMappedFileAccess.ReadWrite);

        _view.Write(4, 100);
        _view.Write(8, 100);
        _view.Write(0, 1);
    }

    public int GameId => _view.ReadInt32(GameIdOffset);

    public void WritePose(double yawDegrees, double pitchDegrees, double rollDegrees)
    {
        var yaw = (float)(yawDegrees * Math.PI / 180.0);
        var pitch = (float)(pitchDegrees * Math.PI / 180.0);
        var roll = (float)(rollDegrees * Math.PI / 180.0);

        // Virtual pose.
        _view.Write(12, yaw);
        _view.Write(16, pitch);
        _view.Write(20, roll);
        _view.Write(24, 0f);
        _view.Write(28, 0f);
        _view.Write(32, 0f);

        // Raw pose. The app currently exposes only the filtered pose.
        _view.Write(36, yaw);
        _view.Write(40, pitch);
        _view.Write(44, roll);
        _view.Write(48, 0f);
        _view.Write(52, 0f);
        _view.Write(56, 0f);

        var gameId = _view.ReadInt32(GameIdOffset);
        if (gameId != _lastGameId)
        {
            // The installed NPClient implementation accepts an all-zero table as
            // unencrypted FreeTrack data.
            _view.Write(TableOffset, 0);
            _view.Write(TableOffset + 4, 0);
            _view.Write(GameId2Offset, gameId);
            _lastGameId = gameId;
        }

        var frame = _view.ReadInt32(0);
        frame = frame >= (1 << 29) ? 1 : frame + 1;
        _view.Write(0, frame);
    }

    public void WriteNeutral() => WritePose(0, 0, 0);

    public void Dispose()
    {
        _view.Dispose();
        _mapping.Dispose();
        _mutex.Dispose();
    }
}
