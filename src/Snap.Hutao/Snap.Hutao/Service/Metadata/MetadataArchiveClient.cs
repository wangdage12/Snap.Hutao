// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Common;
using Microsoft.Win32.SafeHandles;
using Snap.Hutao.Core.IO.Http;
using Snap.Hutao.Service.BackgroundActivity;
using Snap.Hutao.Web.Endpoint.Hutao;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace Snap.Hutao.Service.Metadata;

[Service(ServiceLifetime.Singleton)]
internal sealed partial class MetadataArchiveClient
{
    private const long MaximumArchiveSize = 512L * 1024 * 1024;
    private const long MaximumExtractedSize = 2 * MaximumArchiveSize;
    private const int DownloadConnections = 4;
    private const int MaxPartRetries = 8;
    private static readonly TimeSpan DownloadIdleTimeout = TimeSpan.FromSeconds(HutaoHosts.TimeoutSeconds);
    private static readonly TimeSpan ArchiveRefreshTimeout = TimeSpan.FromMinutes(10);

    private readonly BackgroundActivityOptions backgroundActivityOptions;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly IHutaoEndpointsFactory hutaoEndpointsFactory;
    private readonly MetadataOptions metadataOptions;
    private readonly ITaskContext taskContext;

    [GeneratedConstructor]
    public partial MetadataArchiveClient(IServiceProvider serviceProvider);

    public async Task<string> GetLatestAsync(string? validatedCache, CancellationToken token)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ArchiveRefreshTimeout);
        try
        {
            return await RefreshArchiveAsync(validatedCache, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new HttpRequestException("The metadata archive refresh exceeded its time limit.", ex);
        }
    }

    private async Task<string> RefreshArchiveAsync(string? validatedCache, CancellationToken token)
    {
        using HttpClient client = httpClientFactory.CreateClient();
        Uri endpoint = new(hutaoEndpointsFactory.Create().MetadataLatest());
        MetadataRelease? release;
        using (CancellationTokenSource queryTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            queryTimeout.CancelAfter(HutaoHosts.RequestBudget);
            using HttpRequestMessage request = CreateRequest(endpoint);
            request.Headers.CacheControl = new() { NoCache = true };
            using HttpResponseMessage response = await client.SendAsync(request, queryTimeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            MetadataReleaseResponse? payload = await response.Content.ReadFromJsonAsync<MetadataReleaseResponse>(queryTimeout.Token).ConfigureAwait(false);
            release = payload is { Code: 0 } ? payload.Data : default;
        }

        if (release is not { Size: > 0 and <= MaximumArchiveSize }
            || !MetadataOptions.IsArchiveHash(release.Sha256)
            || string.IsNullOrWhiteSpace(release.DownloadUrl)
            || !Uri.TryCreate(endpoint, release.DownloadUrl, out Uri? downloadUri)
            || downloadUri.Scheme is not ("https" or "http"))
        {
            throw new InvalidDataException("Invalid metadata release manifest.");
        }

        string destination = Path.Combine(metadataOptions.ArchiveDirectory, release.Sha256);
        if (string.Equals(destination, validatedCache, StringComparison.Ordinal)
            || await metadataOptions.ValidateAsync(destination, token).ConfigureAwait(false))
        {
            return destination;
        }

        string staging = Path.Combine(metadataOptions.ArchiveDirectory, $".staging-{Guid.NewGuid():N}");
        string archivePath = Path.Combine(staging, "metadata.zip");
        string extracted = Path.Combine(staging, "data");
        Directory.CreateDirectory(staging);
        try
        {
            BackgroundActivity.BackgroundActivity activity = backgroundActivityOptions.MetadataInitialization;
            DownloadProgress progress = new(activity, taskContext, release.Size);
            Uri apiArchive = new(endpoint, $"zip/{release.Sha256}.zip");
            try
            {
                await DownloadAsync(client, downloadUri, release, archivePath, progress, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (downloadUri != apiArchive && ex is HttpRequestException or DownloadInterruptedException or InvalidDataException)
            {
                // A manifest may advertise an external CDN. The API also serves the verified archive.
                token.ThrowIfCancellationRequested();
                File.Delete(archivePath);
                await DownloadAsync(client, apiArchive, release, archivePath, progress, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();

            await activity.UpdateAsync(taskContext, SH.ServiceMetadataActivityExtracting, false, false, true, true, 0).ConfigureAwait(false);
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                if (archive.Entries.Any(static entry => !entry.FullName.StartsWith("Genshin/", StringComparison.Ordinal)))
                {
                    throw new InvalidDataException("Invalid metadata archive contents.");
                }

                await ExtractAsync(archive, extracted, MaximumExtractedSize, token).ConfigureAwait(false);
            }

            if (!await metadataOptions.ValidateAsync(extracted, token).ConfigureAwait(false))
            {
                throw new InvalidDataException("The metadata archive is incomplete for the current language.");
            }

            token.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                Directory.Delete(destination, true);
            }

            Directory.Move(extracted, destination);
            return destination;
        }
        finally
        {
            Directory.Delete(staging, true);
        }
    }

    private static async Task DownloadAsync(HttpClient client, Uri uri, MetadataRelease release, string path, DownloadProgress progress, CancellationToken token)
    {
        progress.Reset();
        using (SafeFileHandle output = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, options: FileOptions.Asynchronous))
        {
            if (!await TryDownloadRangesAsync(client, uri, output, release.Size, progress, token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                RandomAccess.SetLength(output, 0);
                progress.Reset();
                using HttpResponseMessage response = await SendDownloadRequestAsync(client, uri, null, null, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw new InvalidDataException("The metadata server did not return the full ZIP.");
                }

                await CopyPartAsync(response, output, 0, release.Size, progress, token).ConfigureAwait(false);
            }
        }

        await progress.ShowVerificationAsync().ConfigureAwait(false);
        using FileStream archive = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(archive, token).ConfigureAwait(false);
        if (archive.Length != release.Size || !Convert.ToHexStringLower(hash).Equals(release.Sha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The metadata ZIP failed integrity verification.");
        }
    }

    private static async Task<bool> TryDownloadRangesAsync(HttpClient client, Uri uri, SafeFileHandle output, long size, DownloadProgress progress, CancellationToken token)
    {
        int parts = (int)Math.Min(DownloadConnections, size);
        long firstEnd = (size / parts) - 1;
        try
        {
            using HttpResponseMessage first = await SendDownloadRequestAsync(client, uri, 0, firstEnd, token).ConfigureAwait(false);
            if (first.StatusCode == HttpStatusCode.OK)
            {
                // Some servers ignore Range and send the full archive.
                await CopyPartAsync(first, output, 0, size, progress, token).ConfigureAwait(false);
                return true;
            }

            ValidateRange(first, 0, firstEnd, size);
            RandomAccess.SetLength(output, size);
            await Parallel.ForEachAsync(Enumerable.Range(0, parts), new ParallelOptions
            {
                MaxDegreeOfParallelism = parts,
                CancellationToken = token,
            }, async (part, partToken) =>
            {
                long offset = size * part / parts;
                long end = (size * (part + 1) / parts) - 1;
                HttpResponseMessage? initial = part == 0 ? first : null;
                int previousHost = -1;
                for (int retries = 0; ; retries++)
                {
                    partToken.ThrowIfCancellationRequested();
                    try
                    {
                        using HttpResponseMessage response = initial
                            ?? await SendDownloadRequestAsync(client, uri, offset, end, partToken, previousHost).ConfigureAwait(false);
                        ValidateRange(response, offset, end, size);
                        await CopyPartAsync(response, output, offset, end + 1, progress, partToken).ConfigureAwait(false);
                        return;
                    }
                    catch (DownloadInterruptedException ex) when (retries < MaxPartRetries && ex.Offset <= end)
                    {
                        previousHost = ex.Host;
                        offset = ex.Offset;
                        initial = null;
                    }
                }
            }).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DownloadInterruptedException or HttpRequestException or InvalidDataException)
        {
            // Parallel.ForEachAsync waits for every writer before the file can be reused.
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static async Task ExtractAsync(ZipArchive archive, string directory, long maximumSize, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        long remaining = maximumSize;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName;
            bool isDirectory = name.EndsWith('/');
            string[] segments = (isDirectory ? name[..^1] : name).Split('/');
            if (!name.StartsWith("Genshin/", StringComparison.Ordinal)
                || name.Contains('\\') || name.Contains(':') || name.Any(char.IsControl)
                || segments.Any(static segment => segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ')))
            {
                throw new InvalidDataException("Invalid file path in the metadata ZIP.");
            }

            string path = Path.Join(directory, name);
            if (isDirectory)
            {
                Directory.CreateDirectory(path);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using Stream input = entry.Open();
            using FileStream output = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous);
            int read;
            while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (read > remaining)
                {
                    throw new InvalidDataException("The extracted metadata exceeds its size limit.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }

            if (output.Length != entry.Length)
            {
                throw new InvalidDataException("A file in the metadata ZIP has an unexpected length.");
            }
        }
    }

    private static async Task<HttpResponseMessage> SendDownloadRequestAsync(HttpClient client, Uri uri, long? start, long? end, CancellationToken token, int previousHost = -1)
    {
        using HttpRequestMessage request = CreateRequest(uri);
        if (start.HasValue)
        {
            request.Headers.Range = new RangeHeaderValue(start, end);
        }

        request.Options.Set(HutaoHostHandler.DownloadHost, previousHost);
        request.Headers.AcceptEncoding.ParseAdd("identity");

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(HutaoHostHandler.Handles(uri) ? HutaoHosts.RequestBudget : DownloadIdleTimeout);
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new HttpRequestException("Timed out waiting for metadata ZIP response headers.", ex);
        }
    }

    private static void ValidateRange(HttpResponseMessage response, long start, long end, long size)
    {
        response.EnsureSuccessStatusCode();
        ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range is null
            || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || range.From != start || range.To != end || range.Length != size)
        {
            throw new InvalidDataException("The metadata server returned an invalid byte range.");
        }
    }

    private static async Task CopyPartAsync(HttpResponseMessage response, SafeFileHandle output, long offset, long endExclusive, DownloadProgress progress, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength is long length && length != endExclusive - offset)
        {
            throw new InvalidDataException("The metadata ZIP response has an unexpected length.");
        }

        int host = response.RequestMessage is { } request && HutaoHostHandler.Handles(request.RequestUri)
            && request.Options.TryGetValue(HutaoHostHandler.DownloadHost, out int index) ? index : -1;
        using Stream input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        byte[] buffer = new byte[81920];
        while (true)
        {
            int read;
            timeout.CancelAfter(DownloadIdleTimeout);
            try
            {
                read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                throw new DownloadInterruptedException(host, offset, "Timed out reading the metadata ZIP response body.", ex);
            }
            catch (IOException ex) when (!token.IsCancellationRequested)
            {
                throw new DownloadInterruptedException(host, offset, "The metadata ZIP response ended unexpectedly.", ex);
            }
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);

            if (read == 0 && offset == endExclusive)
            {
                if (host >= 0)
                {
                    HutaoHosts.Shared.Report(host, true);
                }

                return;
            }

            if (read == 0)
            {
                throw new DownloadInterruptedException(host, offset, "The metadata ZIP response ended unexpectedly.");
            }

            if (read > endExclusive - offset)
            {
                throw new InvalidDataException("The metadata ZIP response has an unexpected length.");
            }

            await RandomAccess.WriteAsync(output, buffer.AsMemory(0, read), offset, token).ConfigureAwait(false);
            offset += read;
            progress.Advance(read);
        }
    }

    private static HttpRequestMessage CreateRequest(Uri uri)
    {
        HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Options.Set(RetryHttpHandler.DisableRetry, true);
        return request;
    }

    private sealed class DownloadProgress(BackgroundActivity.BackgroundActivity activity, ITaskContext taskContext, long total)
    {
        private readonly Lock syncRoot = new();
        private long downloaded;
        private long lastReported;

        public void Advance(int bytes)
        {
            lock (syncRoot)
            {
                downloaded += bytes;
                if (downloaded == total || Stopwatch.GetElapsedTime(lastReported) >= TimeSpan.FromMilliseconds(250))
                {
                    Report();
                }
            }
        }

        public void Reset()
        {
            // Called before starting any workers or after all of them have stopped.
            downloaded = 0;
            Report();
        }

        public ValueTask ShowVerificationAsync()
        {
            return activity.UpdateAsync(taskContext, SH.ServiceMetadataActivityVerifying, false, false, true, true, 0);
        }

        private void Report()
        {
            lastReported = Stopwatch.GetTimestamp();
            string description = SH.FormatServiceMetadataActivityDownloading(
                Converters.ToFileSizeString(downloaded), Converters.ToFileSizeString(total));
            activity.Update(taskContext, description, false, false, true, false, (double)downloaded / total);
        }
    }

    private sealed class DownloadInterruptedException : IOException
    {
        public DownloadInterruptedException(int host, long offset, string message, Exception? inner = null)
            : base(message, inner)
        {
            Host = host;
            Offset = offset;
            if (host >= 0)
            {
                HutaoHosts.Shared.Report(host, false);
            }
        }

        public int Host { get; }

        public long Offset { get; }
    }

    private sealed record MetadataReleaseResponse(int Code, MetadataRelease? Data);

    private sealed record MetadataRelease(
        [property: JsonPropertyName("sha256")] string Sha256,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("download_url")] string DownloadUrl);
}
