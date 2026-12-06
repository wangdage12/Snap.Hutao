// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Common;
using LibGit2Sharp;
using Snap.Hutao.Core;
using Snap.Hutao.Core.IO;
using Snap.Hutao.Core.IO.Http.Proxy;
using Snap.Hutao.Core.Setting;
using Snap.Hutao.Service.BackgroundActivity;
using Snap.Hutao.Service.Metadata;
using Snap.Hutao.Web.Hutao;
using Snap.Hutao.Web.Hutao.Response;
using Snap.Hutao.Web.Response;
using System.Collections.Immutable;
using System.IO;

namespace Snap.Hutao.Service.Git;

[Service(ServiceLifetime.Singleton, typeof(IGitRepositoryService))]
internal sealed partial class GitRepositoryService : IGitRepositoryService
{
    private const string MetadataRepositoryName = "Snap.Metadata";
    private const string MetadataRepositoryFallbackUrl = "https://github.com/wangdage12/Snap.Metadata.git";

    private readonly AsyncKeyedLock<string> repoLock = new();
    private readonly BackgroundActivityOptions backgroundActivityOptions;
    private readonly ILogger<GitRepositoryService> logger;
    private readonly MetadataOptions metadataOptions;
    private readonly IServiceProvider serviceProvider;
    private readonly ITaskContext taskContext;

    [GeneratedConstructor]
    public partial GitRepositoryService(IServiceProvider serviceProvider);

    static GitRepositoryService()
    {
        GlobalSettings.SetConfigSearchPaths(ConfigurationLevel.ProgramData, string.Empty);
        GlobalSettings.SetConfigSearchPaths(ConfigurationLevel.Global, string.Empty);
        GlobalSettings.SetConfigSearchPaths(ConfigurationLevel.System, string.Empty);
        GlobalSettings.SetConfigSearchPaths(ConfigurationLevel.Xdg, string.Empty);
        GlobalSettings.SetOwnerValidation(false);
    }

    public async ValueTask<ValueResult<bool, ValueDirectory>> EnsureRepositoryAsync(string name, CancellationToken token = default, string? destination = null)
    {
        if (LocalSetting.Get(MetadataOptions.RepositoryOverrideSetting, false))
        {
            return new(true, Path.GetFullPath(Path.Combine(HutaoRuntime.GetDataRepositoryDirectory(), name)));
        }

        using (await repoLock.LockAsync(name).ConfigureAwait(false))
        {
            ImmutableArray<GitRepository> infos = [];
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                HutaoInfrastructureClient infrastructureClient = scope.ServiceProvider.GetRequiredService<HutaoInfrastructureClient>();
                bool notifyFailure = destination is null;
                using CancellationTokenSource queryTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (!notifyFailure)
                {
                    queryTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                }

                try
                {
                    HutaoResponse<ImmutableArray<GitRepository>> response = await infrastructureClient.GetGitRepositoryAsync(name, queryTimeout.Token, notifyFailure).ConfigureAwait(false);
                    bool valid = notifyFailure
                        ? ResponseValidator.TryValidate(response, scope.ServiceProvider, out infos)
                        : ResponseValidator.TryValidateWithoutUINotification(response, out infos);
                    if (!valid)
                    {
                        infos = [];
                    }
                }
                catch (OperationCanceledException) when (!notifyFailure && !token.IsCancellationRequested)
                {
                    logger.LogDebug("Metadata Git URLs could not be queried in time.");
                }
            }

            token.ThrowIfCancellationRequested();
            if (name == MetadataRepositoryName)
            {
                GitRepository? localPrimary = TryGetLocalOrigin(metadataOptions.GitDirectory);
                GitRepository? localFallback = TryGetLocalOrigin(metadataOptions.AlternateGitDirectory);
                IEnumerable<GitRepository> candidates = infos
                    .Where(static repository => IsGitHttpUrl(repository.HttpsUrl))
                    .Concat(new[] { localPrimary, localFallback }.OfType<GitRepository>());
                if (!candidates.Any())
                {
                    Uri fallbackUrl = new(MetadataRepositoryFallbackUrl);
                    candidates = new[]
                    {
                        new GitRepository
                        {
                            Name = MetadataRepositoryName,
                            HttpsUrl = fallbackUrl,
                            WebUrl = fallbackUrl,
                            Type = GitRepositoryType.Public,
                            Branch = "main",
                        },
                    };
                }

                infos = [.. candidates.DistinctBy(static repository => (repository.HttpsUrl, repository.Branch))];
            }

            if (infos.IsDefaultOrEmpty)
            {
                return new(false, default);
            }

            string directory = Path.GetFullPath(destination ?? Path.Combine(HutaoRuntime.GetDataRepositoryDirectory(), name));
            BackgroundActivity.BackgroundActivity activity = GetActivityByName(name);
            // Metadata refresh owns the activity's end state when Git is used as a fallback.
            bool ownsActivity = destination is null;

            bool succeeded = false;
            List<Exception> exceptions = [];
            try
            {
                if (ownsActivity)
                {
                    await activity.UpdateAsync(taskContext, SH.ServiceBackgroundActivityDefaultDescription, false, false, true, true, 0).ConfigureAwait(false);
                    await activity.NotifyAsync(taskContext).ConfigureAwait(false);
                }

                foreach (GitRepository info in RepositoryAffinity.Sort(infos))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        ValueResult<bool, ValueDirectory> result = EnsureRepository(activity, directory, info, false, token);
                        succeeded = true;
                        return result;
                    }
                    catch (Exception first) when (!token.IsCancellationRequested)
                    {
                        logger.LogWarning(first, "Failed to update repository in {Directory}", directory);
                        exceptions.Add(first);
                        try
                        {
                            ValueResult<bool, ValueDirectory> result = EnsureRepository(activity, directory, info, true, token);
                            succeeded = true;
                            return result;
                        }
                        catch (Exception second) when (!token.IsCancellationRequested)
                        {
                            exceptions.Add(second);
                        }
                    }
                }
            }
            finally
            {
                if (ownsActivity)
                {
                    await activity.UpdateAsync(taskContext,
                        succeeded ? SH.ServiceGitRepositoryOperationCompleted : SH.ServiceGitRepositoryOperationFailed,
                        succeeded, !succeeded, false, false, succeeded ? 1 : 0).ConfigureAwait(false);
                    await activity.NotifyAsync(taskContext).ConfigureAwait(false);
                }
            }

            throw new GitRepositoryException(SH.ServiceGitRepositoryOperationFailed, exceptions);
        }
    }

    private GitRepository? TryGetLocalOrigin(string directory)
    {
        try
        {
            if (Repository.IsValid(directory))
            {
                using Repository repository = new(directory);
                string? source = repository.Network.Remotes["origin"]?.Url;
                if (Uri.TryCreate(source, UriKind.Absolute, out Uri? url) && IsGitHttpUrl(url))
                {
                    return new()
                    {
                        Name = MetadataRepositoryName,
                        HttpsUrl = url,
                        WebUrl = url,
                        Type = GitRepositoryType.Public,
                        Branch = repository.Info.IsHeadDetached ? null : repository.Head.FriendlyName,
                    };
                }
            }
        }
        catch (LibGit2SharpException ex)
        {
            logger.LogDebug(ex, "Could not read the cached metadata Git URL.");
        }

        return null;
    }

    private static bool IsGitHttpUrl(Uri? url)
    {
        return url is { IsAbsoluteUri: true, Scheme: "https" or "http", UserInfo.Length: 0 };
    }

    private ValueResult<bool, ValueDirectory> EnsureRepository(BackgroundActivity.BackgroundActivity activity, string directory, GitRepository info, bool forceInvalid, CancellationToken token)
    {
        // Increase & decrease count in the same method, so that crash in the middle can correctly count as failure.
        RepositoryAffinity.IncreaseFailure(info);

        // Debug: Log the initial state
        bool isRepoValid = Repository.IsValid(directory);
        bool directoryExists = Directory.Exists(directory);

        logger.LogInformation("[Metadata] Checking repository: Directory={Directory}, Exists={Exists}, IsValid={IsValid}, ForceInvalid={ForceInvalid}",
            directory, directoryExists, isRepoValid, forceInvalid);

        FetchOptions fetchOptions = new()
        {
            Depth = 1,
            Prune = true,
            TagFetchMode = TagFetchMode.None,
            ProxyOptions =
            {
                ProxyType = ProxyType.Auto,
                Url = HttpProxyUsingSystemProxy.Instance.CurrentProxyUri,
            },
            CredentialsProvider = (url, user, types) => string.IsNullOrEmpty(info.Token)
                ? default
                : new UsernamePasswordCredentials
                {
                    Username = info.Username,
                    Password = info.Token,
                },
            OnProgress = output =>
            {
                int idx = output.AsSpan().IndexOfAny("\r\n");
                activity.Update(taskContext, idx > 0 ? output.Substring(0, idx) : output, false, false, true, true, token: token);
                return !token.IsCancellationRequested;
            },
            OnTransferProgress = progress =>
            {
                double progressValue = progress.TotalObjects == 0 ? 0 : (double)progress.ReceivedObjects / progress.TotalObjects;
                activity.Update(taskContext, $"{progress.ReceivedObjects}/{progress.TotalObjects}, {Converters.ToFileSizeString(progress.ReceivedBytes)}", false, false, true, false, progressValue, token);
                return !token.IsCancellationRequested;
            },
        };

        if (forceInvalid || !isRepoValid)
        {
            // Debug: Log why we're cloning
            string reason = forceInvalid
                ? SH.ServiceGitRepositoryCloneReasonForceInvalid
                : SH.ServiceGitRepositoryCloneReasonInvalidRepo;
            logger.LogInformation("[Metadata] Cloning repository: Reason={Reason}, Url={Url}", reason, info.HttpsUrl.OriginalString);
            activity.Update(taskContext, reason, false, false, true, true, 0, token);

            if (directoryExists)
            {
                logger.LogInformation("[Metadata] Deleting existing directory before clone");
                Directory.SetReadOnly(directory, false);
                Directory.Delete(directory, true);
            }

            Repository.AdvancedClone(info.HttpsUrl.OriginalString, directory, new(fetchOptions)
            {
                Checkout = true,
                BranchName = info.Branch,
            });

            logger.LogInformation("[Metadata] Clone completed successfully");
        }
        else
        {
            // Debug: Log that we're updating
            logger.LogInformation("[Metadata] Updating existing repository");
            activity.Update(taskContext, SH.ServiceGitRepositoryUpdatingExisting, false, false, true, true, 0, token);

            // We need to ensure local repo is up to date
            using (Repository repo = new(directory))
            {
                Configuration config = repo.Config;
                config.Set("core.longpaths", true);
                config.Set("safe.directory", true);
                if (string.IsNullOrEmpty(fetchOptions.ProxyOptions.Url))
                {
                    config.Unset("http.proxy");
                    config.Unset("https.proxy");
                }
                else
                {
                    config.Set("http.proxy", fetchOptions.ProxyOptions.Url);
                    config.Set("https.proxy", fetchOptions.ProxyOptions.Url);
                }

                repo.Network.Remotes.Update("origin", remote => remote.Url = info.HttpsUrl.OriginalString);
                repo.RemoveUntrackedFiles();
                fetchOptions.UpdateFetchHead = false;
                string branch = info.Branch ?? (repo.Info.IsHeadDetached ? "main" : repo.Head.FriendlyName);
                Commands.Fetch(repo, "origin",
                    new[] { $"+refs/heads/{branch}:refs/remotes/origin/{branch}" }, fetchOptions, default);

                // Manually patch .git/shallow file
                File.WriteAllText(Path.Combine(directory, ".git", "shallow"), string.Join("", repo.Branches.Where(static branch => branch.IsRemote).Select(static branch => $"{branch.Tip.Sha}\n")));

                Branch remoteBranch = repo.Branches[$"origin/{branch}"];
                Branch localBranch = repo.Branches[branch] ?? repo.CreateBranch(branch, remoteBranch.Tip);
                repo.Branches.Update(localBranch, b => b.TrackedBranch = remoteBranch.CanonicalName);
                Commands.Checkout(repo, localBranch);
                repo.Reset(ResetMode.Hard, remoteBranch.Tip);
                repo.RemoveUntrackedFiles();
            }

            logger.LogInformation("[Metadata] Update completed successfully");
        }

        token.ThrowIfCancellationRequested();
        RepositoryAffinity.DecreaseFailure(info);
        return new(true, directory);
    }

    private BackgroundActivity.BackgroundActivity GetActivityByName(string name)
    {
        return name switch
        {
            "Snap.Metadata" => backgroundActivityOptions.MetadataInitialization,
            "Snap.ContentDelivery" => backgroundActivityOptions.FullTrustInitialization,
            _ => backgroundActivityOptions.Default,
        };
    }
}
