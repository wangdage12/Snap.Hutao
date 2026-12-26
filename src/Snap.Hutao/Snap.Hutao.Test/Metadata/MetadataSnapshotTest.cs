using Snap.Hutao.Service.Metadata;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Test.Metadata;

[TestClass]
public sealed class MetadataSnapshotTest
{
    [TestMethod]
    public async Task RebuildsWhenVersionChangesBetweenFiles()
    {
        Source source = new();
        IMetadataServiceInitialization service = source;
        int reads = 0;
        (long first, long second) = await service.ReadConsistentAsync(token =>
        {
            long before = source.CacheVersion;
            if (++reads == 1)
            {
                source.CacheVersion++;
            }

            return ValueTask.FromResult((before, source.CacheVersion));
        }, default);
        Assert.AreEqual(2, reads);
        Assert.AreEqual(2L, first);
        Assert.AreEqual(first, second);
    }

    [TestMethod]
    public async Task StopsRebuildingOnCancellation()
    {
        Source source = new();
        IMetadataServiceInitialization service = source;
        using CancellationTokenSource cancellation = new();
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ReadConsistentAsync(token =>
        {
            source.CacheVersion++;
            cancellation.Cancel();
            return ValueTask.FromResult(false);
        }, cancellation.Token).AsTask());
    }

    private sealed class Source : IMetadataServiceInitialization
    {
        public long CacheVersion { get; set; } = 1;

        public ValueTask InitializeInternalAsync(CancellationToken token = default) => ValueTask.CompletedTask;
    }
}
