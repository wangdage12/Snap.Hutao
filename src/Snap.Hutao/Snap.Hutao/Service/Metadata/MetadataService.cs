// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Microsoft.Extensions.Caching.Memory;
using Snap.Hutao.Core.Diagnostics;
using Snap.Hutao.Core.ExceptionService;
using Snap.Hutao.Core.IO;
using Snap.Hutao.Core.LifeCycle;
using Snap.Hutao.Core.Setting;
using Snap.Hutao.Service.BackgroundActivity;
using Snap.Hutao.Service.Git;
using Snap.Hutao.Service.Notification;
using System.Collections.Immutable;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;

namespace Snap.Hutao.Service.Metadata;

internal sealed record MetadataUpdatedMessage(long Version);

[Service(ServiceLifetime.Singleton, typeof(IMetadataService))]
internal sealed partial class MetadataService : IMetadataService, IDisposable
{
    private readonly TaskCompletionSource initializeCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly MemoryCache metadataCache = new(new MemoryCacheOptions());
    private readonly Lock startupFailureSyncRoot = new();
    private readonly AsyncLock initializationLock = new();
    private readonly AsyncLock metadataFilesLock = new();

    private readonly BackgroundActivityOptions backgroundActivityOptions;
    private readonly IGitRepositoryService gitRepositoryService;
    private readonly ILogger<MetadataService> logger;
    private readonly MetadataArchiveClient metadataArchiveClient;
    private readonly MetadataOptions metadataOptions;
    private readonly JsonSerializerOptions options;
    private readonly StartupRequestService startupRequestService;
    private readonly IMessenger messenger;
    private readonly ITaskContext taskContext;

    private string? activeDirectory;
    private long cacheVersion = 1;
    private Task<bool>? refreshTask;
    private ICommand? retryNotificationCommand;

    [GeneratedConstructor]
    public partial MetadataService(IServiceProvider serviceProvider);

    public IMemoryCache MemoryCache => metadataCache;

    public long CacheVersion { get => Volatile.Read(ref cacheVersion); }

    public void Dispose() => metadataCache.Dispose();

    public async ValueTask<bool> InitializeAsync()
    {
        await initializeCompletionSource.Task.ConfigureAwait(false);
        return Volatile.Read(ref activeDirectory) is not null;
    }

    public async ValueTask InitializeInternalAsync(CancellationToken token = default)
    {
        using (await initializationLock.LockAsync().ConfigureAwait(false))
        {
            if (initializeCompletionSource.Task.IsCompleted)
            {
                return;
            }

            try
            {
                if (LocalSetting.Get(MetadataOptions.RepositoryOverrideSetting, false))
                {
                    Volatile.Write(ref activeDirectory, metadataOptions.GitDirectory);
                    backgroundActivityOptions.MetadataInitialization.UpdateAsync(
                        taskContext, SH.ServiceMetadataActivityLocal, true, false, false, false).SafeForget();
                    return;
                }

                string? cached = await metadataOptions.GetCachedDirectoryAsync(token).ConfigureAwait(false);
                Volatile.Write(ref activeDirectory, cached);
                refreshTask = Task.Run(() => RefreshAsync(cached, token));
                if (cached is null)
                {
                    await refreshTask.ConfigureAwait(false);
                }
                else
                {
                    refreshTask.SafeForget();
                }
            }
            finally
            {
                initializeCompletionSource.TrySetResult();
            }
        }
    }

    public async ValueTask<ImmutableArray<T>> FromCacheOrFileAsync<T>(MetadataFileStrategy strategy, CancellationToken token)
        where T : class
    {
        using (await metadataFilesLock.LockAsync().ConfigureAwait(false))
        {
            string? directory = Volatile.Read(ref activeDirectory);
            Verify.Operation(directory is not null, SH.ServiceMetadataNotInitialized);
            string cacheKey = $"{nameof(MetadataService)}.Cache.{strategy.Name}.v{CacheVersion}";

            if (MemoryCache.TryGetValue(cacheKey, out object? value))
            {
                ArgumentNullException.ThrowIfNull(value);
                return Unsafe.Unbox<ImmutableArray<T>>(value);
            }

            return strategy.IsScattered
                ? await FromCacheOrScatteredFileAsync<T>(directory!, strategy, cacheKey, token).ConfigureAwait(false)
                : await FromCacheOrSingleFileAsync<T>(directory!, strategy, cacheKey, token).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> RetryRefreshAsync(CancellationToken token)
    {
        Task<bool> pending;
        using (await initializationLock.LockAsync().ConfigureAwait(false))
        {
            if (refreshTask is { IsCompletedSuccessfully: true, Result: true })
            {
                return true;
            }

            if (refreshTask is null || refreshTask.IsCompleted)
            {
                string? cached = Volatile.Read(ref activeDirectory) ?? await metadataOptions.GetCachedDirectoryAsync(token).ConfigureAwait(false);
                Volatile.Write(ref refreshTask, Task.Run(() => RefreshAsync(cached, token)));
            }

            pending = refreshTask;
        }

        return await pending.ConfigureAwait(false);
    }

    private async Task<bool> RefreshAsync(string? cached, CancellationToken token)
    {
        using (ValueStopwatch.MeasureExecution(logger))
        {
            BackgroundActivity.BackgroundActivity activity = backgroundActivityOptions.MetadataInitialization;
            await activity.UpdateAsync(taskContext, SH.ServiceMetadataActivityChecking, false, false, true, true, 0).ConfigureAwait(false);
            await activity.NotifyAsync(taskContext).ConfigureAwait(false);

            bool succeeded = false;
            bool changed = false;
            try
            {
                token.ThrowIfCancellationRequested();
                string? updated;
                try
                {
                    updated = await metadataArchiveClient.GetLatestAsync(cached, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                    or JsonException or UnauthorizedAccessException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    logger.LogWarning(ex, "Could not update metadata from the ZIP release. Trying Git.");
                    await activity.UpdateAsync(taskContext, SH.ServiceMetadataActivityGit, false, false, true, true, 0).ConfigureAwait(false);
                    string target = string.Equals(cached, metadataOptions.GitDirectory, StringComparison.Ordinal)
                        ? metadataOptions.AlternateGitDirectory
                        : metadataOptions.GitDirectory;
                    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(5));
                    CancellationToken gitToken = timeout.Token;
                    Task<ValueResult<bool, ValueDirectory>> gitRefresh = Task.Run(
                        () => gitRepositoryService.EnsureRepositoryAsync("Snap.Metadata", gitToken, target).AsTask(),
                        gitToken);
                    (bool success, ValueDirectory directory) = await gitRefresh.WaitAsync(gitToken).ConfigureAwait(false);
                    updated = success && await metadataOptions.ValidateAsync(directory, gitToken).ConfigureAwait(false) ? directory : null;
                }

                if (updated is null)
                {
                    return false;
                }

                string? previous;
                using (await metadataFilesLock.LockAsync().ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    metadataOptions.SetPreferred(updated);
                    previous = Volatile.Read(ref activeDirectory);
                    changed = !string.Equals(previous, updated, StringComparison.Ordinal);
                    Volatile.Write(ref activeDirectory, updated);

                    if (changed)
                    {
                        // Serialize with dictionary publication in StoreForVersion.
                        lock (this)
                        {
                            Interlocked.Increment(ref cacheVersion);
                            metadataCache.Clear();
                        }
                    }
                }

                if (changed && (previous is not null || initializeCompletionSource.Task.IsCompleted))
                {
                    messenger.Send(new MetadataUpdatedMessage(CacheVersion));
                }

                CleanArchiveCache(updated, previous);
                succeeded = true;
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is GitRepositoryException or HttpRequestException or IOException
                or UnauthorizedAccessException or OperationCanceledException)
            {
                logger.LogWarning(ex, "Metadata initialization could not refresh the local data.");
                return false;
            }
            finally
            {
                string failureMessage = cached is null ? SH.CoreStartupMetadataUnavailable : SH.CoreStartupMetadataCached;
                bool canceled = !succeeded && token.IsCancellationRequested;
                string description = succeeded
                    ? (changed ? SH.CoreStartupMetadataUpdated : SH.ServiceMetadataActivityUpToDate)
                    : (canceled ? SH.ServiceMetadataActivityCanceled : SH.ServiceMetadataActivityFailed);
                await activity.UpdateAsync(taskContext, description, succeeded, !succeeded && !canceled, false, false, succeeded ? 1 : 0).ConfigureAwait(false);
                await activity.NotifyAsync(taskContext).ConfigureAwait(false);

                if (succeeded)
                {
                    ICommand? command;
                    lock (startupFailureSyncRoot)
                    {
                        command = retryNotificationCommand;
                        retryNotificationCommand = null;
                    }
                    if (command is not null)
                    {
                        startupRequestService.Dismiss(command);
                    }

                    if (changed)
                    {
                        messenger.Send(InfoBarMessage.Success(SH.CoreStartupMetadataUpdated));
                    }
                }
                else if (!canceled)
                {
                    lock (startupFailureSyncRoot)
                    {
                        retryNotificationCommand ??= startupRequestService.NotifyFailure(failureMessage, RetryRefreshAsync, token);
                    }
                }
            }
        }
    }

    private void CleanArchiveCache(string updated, string? active)
    {
        try
        {
            foreach (string path in Directory.EnumerateDirectories(metadataOptions.ArchiveDirectory))
            {
                if (MetadataOptions.IsArchiveHash(Path.GetFileName(path))
                    && !string.Equals(path, updated, StringComparison.Ordinal)
                    && !string.Equals(path, active, StringComparison.Ordinal))
                {
                    Directory.Delete(path, true);
                }
            }
        }
        catch (IOException ex)
        {
            logger.LogDebug(ex, "Could not remove an old metadata archive.");
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogDebug(ex, "Could not remove an old metadata archive.");
        }
    }

    private async ValueTask<ImmutableArray<T>> FromCacheOrSingleFileAsync<T>(string directory, MetadataFileStrategy strategy, string cacheKey, CancellationToken token)
        where T : class
    {
        string path = metadataOptions.GetLocalizedPath(directory, $"{strategy.Name}.json");
        if (!File.Exists(path))
        {
            FileNotFoundException exception = new(SH.ServiceMetadataFileNotFound, strategy.Name);
            throw HutaoException.Throw(SH.ServiceMetadataFileNotFound, exception);
        }

        using (Stream fileStream = File.OpenRead(path))
        {
            try
            {
                ImmutableArray<T> result = await JsonSerializer.DeserializeAsync<ImmutableArray<T>>(fileStream, options, token).ConfigureAwait(false);
                return MemoryCache.Set(cacheKey, result);
            }
            catch (Exception ex)
            {
                ex.Data.Add("FileName", strategy.Name);
                throw;
            }
        }
    }

    private async ValueTask<ImmutableArray<T>> FromCacheOrScatteredFileAsync<T>(string directory, MetadataFileStrategy strategy, string cacheKey, CancellationToken token)
        where T : class
    {
        string path = metadataOptions.GetLocalizedPath(directory, strategy.Name);
        if (!Directory.Exists(path))
        {
            DirectoryNotFoundException exception = new(SH.ServiceMetadataFileNotFound);
            throw HutaoException.Throw(SH.ServiceMetadataFileNotFound, exception);
        }

        ImmutableArray<T>.Builder results = ImmutableArray.CreateBuilder<T>();
        foreach (string file in Directory.GetFiles(path, "*.json"))
        {
            string fileName = $"{strategy.Name}/{Path.GetFileNameWithoutExtension(file)}";
            using (Stream fileStream = File.OpenRead(file))
            {
                try
                {
                    T? result = await JsonSerializer.DeserializeAsync<T>(fileStream, options, token).ConfigureAwait(false);
                    ArgumentNullException.ThrowIfNull(result);
                    results.Add(result);
                }
                catch (Exception ex)
                {
                    ex.Data.Add("FileName", fileName);
                    throw;
                }
            }
        }

        return MemoryCache.Set(cacheKey, results.ToImmutable());
    }
}
