// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Service.Metadata;

internal interface IMetadataServiceInitialization
{
    long CacheVersion { get; }

    ValueTask InitializeInternalAsync(CancellationToken token = default);

    // A refresh can commit between any two file reads. Publish only a complete snapshot.
    async ValueTask<T> ReadConsistentAsync<T>(Func<CancellationToken, ValueTask<T>> read, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            long version = CacheVersion;
            T result = await read(token).ConfigureAwait(false);
            if (version == CacheVersion)
            {
                return result;
            }
        }
    }
}