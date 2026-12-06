// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Service.Metadata;

internal sealed class MetadataFileStrategy
{
    private readonly Func<Stream, JsonSerializerOptions, CancellationToken, ValueTask<bool>> validateFile;

    private MetadataFileStrategy(string fileName, bool isScattered, Func<Stream, JsonSerializerOptions, CancellationToken, ValueTask<bool>> validateFile)
    {
        Name = fileName;
        IsScattered = isScattered;
        this.validateFile = validateFile;
    }

    public string Name { get; }

    public bool IsScattered { get; }

    public static MetadataFileStrategy Create<T>(string fileName, bool isScattered = false)
        where T : class
    {
        return new(fileName, isScattered, isScattered
            ? static async (stream, options, token) => await JsonSerializer.DeserializeAsync<T>(stream, options, token).ConfigureAwait(false) is not null
            : static async (stream, options, token) =>
            {
                ImmutableArray<T> items = await JsonSerializer.DeserializeAsync<ImmutableArray<T>>(stream, options, token).ConfigureAwait(false);
                return !items.IsDefault && items.All(static item => item is not null);
            });
    }

    public async ValueTask<bool> ValidateFileAsync(string path, JsonSerializerOptions options, CancellationToken token)
    {
        using Stream stream = File.OpenRead(path);
        try
        {
            return await validateFile(stream, options, token).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            throw new JsonException("The metadata file uses invalid JSON converter configuration.", ex);
        }
    }
}
