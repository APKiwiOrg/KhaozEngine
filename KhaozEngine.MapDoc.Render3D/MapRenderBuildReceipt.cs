using System;
using System.Threading;

namespace KhaozEngine.MapDoc.Render3D;

internal enum MapRenderBuildEnd { Published, Refused, Superseded }

internal sealed record MapRenderBuildReceipt(long Epoch, int Areas, int KeptAreas, long? StartingCpuBytes,
    long PeakLeaseBytes, long PeakPreparedBytes, long PeakUploadCpuBytes, MapRenderBuildEnd End);

internal sealed class MapRenderBuildProgress(long epoch, int areas)
{
    long _startingCpu = -1, _leasePeak, _preparedPeak, _uploadPeak;
    int _keptAreas;

    internal void Start(long cpu) => Volatile.Write(ref _startingCpu, cpu);
    internal void KeepArea() => Interlocked.Increment(ref _keptAreas);
    internal void Lease(long bytes) => Volatile.Write(ref _leasePeak, Math.Max(_leasePeak, bytes));
    internal void Prepared(long bytes) => Volatile.Write(ref _preparedPeak, bytes);
    internal void Upload(long bytes) => _uploadPeak = Math.Max(_uploadPeak, bytes);

    internal MapRenderBuildReceipt Finish(MapRenderBuildEnd end)
    {
        long starting = Volatile.Read(ref _startingCpu);
        return new(epoch, areas, Volatile.Read(ref _keptAreas), starting < 0 ? null : starting,
            Volatile.Read(ref _leasePeak), Volatile.Read(ref _preparedPeak), _uploadPeak, end);
    }
}
