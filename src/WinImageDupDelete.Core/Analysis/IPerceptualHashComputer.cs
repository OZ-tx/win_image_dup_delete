namespace WinImageDupDelete.Core.Analysis;

public interface IPerceptualHashComputer
{
    string BackendName { get; }

    ulong[] ComputeHashes(IReadOnlyList<byte[]> rgbaImages, CancellationToken cancellationToken = default);
}

public sealed class CpuPerceptualHashComputer : IPerceptualHashComputer
{
    public string BackendName => "CPU";

    public ulong[] ComputeHashes(IReadOnlyList<byte[]> rgbaImages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rgbaImages);
        var hashes = new ulong[rgbaImages.Count];
        for (var index = 0; index < rgbaImages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hashes[index] = PerceptualHash.Compute(rgbaImages[index], 32, 32);
        }

        return hashes;
    }
}
