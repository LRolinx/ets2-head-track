using System.IO.MemoryMappedFiles;
using EtHeadTrack.Output;

const string mapName = "ET_HeadTrack_ProtocolSmoke";
const string mutexName = "ET_HeadTrack_ProtocolSmoke_Mutex";

using var output = new FreeTrackOutput(mapName, mutexName);
using var mapping = MemoryMappedFile.OpenExisting(
    mapName, MemoryMappedFileRights.ReadWrite);
using var view = mapping.CreateViewAccessor(
    0, 108, MemoryMappedFileAccess.ReadWrite);

view.Write(92, 77);
output.WritePose(90, -30, 15);

static void Near(string name, float actual, double expected)
{
    if (Math.Abs(actual - expected) > 1e-5)
        throw new Exception($"{name}: expected {expected}, got {actual}");
}

if (view.ReadInt32(4) != 100 || view.ReadInt32(8) != 100)
    throw new Exception("Camera dimensions are at incorrect offsets.");
if (view.ReadInt32(0) <= 1)
    throw new Exception("DataID was not advanced.");

Near("yaw", view.ReadSingle(12), Math.PI / 2);
Near("pitch", view.ReadSingle(16), -Math.PI / 6);
Near("roll", view.ReadSingle(20), Math.PI / 12);
Near("raw yaw", view.ReadSingle(36), Math.PI / 2);

if (view.ReadInt32(92) != 77 || view.ReadInt32(104) != 77)
    throw new Exception("GameID handshake is invalid.");
if (view.ReadInt32(96) != 0 || view.ReadInt32(100) != 0)
    throw new Exception("NPClient encryption table should be empty.");

Console.WriteLine("FreeTrack shared-memory layout smoke test passed.");
