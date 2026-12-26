using Snap.Hutao.Model.Entity;
using Snap.Hutao.Model.InterChange.Achievement;
using Snap.Hutao.Service.Hutao;
using Snap.Hutao.Web.Hutao.Achievement;
using Snap.Hutao.Web.Hutao.Response;
using Snap.Hutao.Web.Response;
using System.Collections.Immutable;

namespace Snap.Hutao.Service.Achievement;

[Service(ServiceLifetime.Scoped, typeof(IAchievementHutaoCloudService))]
internal sealed partial class AchievementHutaoCloudService : IAchievementHutaoCloudService
{
    private readonly IAchievementService achievementService;
    private readonly HutaoUserOptions hutaoUserOptions;
    private readonly IServiceProvider serviceProvider;

    [GeneratedConstructor]
    public partial AchievementHutaoCloudService(IServiceProvider serviceProvider);

    public async ValueTask<HutaoResponse<ImmutableArray<AchievementEntry>>> GetEntriesAsync(CancellationToken token = default)
    {
        using IServiceScope scope = serviceProvider.CreateScope();
        string? accessToken = await hutaoUserOptions.GetAccessTokenAsync(token).ConfigureAwait(false);
        HomaAchievementClient client = scope.ServiceProvider.GetRequiredService<HomaAchievementClient>();
        return await client.GetEntriesAsync(accessToken, token).ConfigureAwait(false);
    }

    public async ValueTask<ValueResult<bool, string>> UploadAsync(AchievementArchive archive, CancellationToken token = default)
    {
        if (await hutaoUserOptions.GetIsHutaoCloudAllowedAsync(token).ConfigureAwait(false) is not (true, { } accessToken))
        {
            return new(false, SH.ViewPageGachaLogHutaoCloudNotAllowed);
        }

        UIAF uiaf = await achievementService.ExportToUIAFAsync(archive).ConfigureAwait(false);
        using IServiceScope scope = serviceProvider.CreateScope();
        HomaAchievementClient client = scope.ServiceProvider.GetRequiredService<HomaAchievementClient>();
        HutaoResponse response = await client.UploadAsync(accessToken, archive.Name, uiaf.List, token).ConfigureAwait(false);
        return ResponseValidator.TryValidate(response, scope.ServiceProvider)
            ? new(true, response.Message)
            : new(false, response.Message);
    }

    public async ValueTask<ValueResult<bool, string>> SynchronizeAsync(AchievementArchive archive, CancellationToken token = default)
    {
        if (await hutaoUserOptions.GetIsHutaoCloudAllowedAsync(token).ConfigureAwait(false) is not (true, { } accessToken))
        {
            return new(false, SH.ViewPageGachaLogHutaoCloudNotAllowed);
        }

        UIAF local = await achievementService.ExportToUIAFAsync(archive).ConfigureAwait(false);
        using IServiceScope scope = serviceProvider.CreateScope();
        HomaAchievementClient client = scope.ServiceProvider.GetRequiredService<HomaAchievementClient>();
        HutaoResponse<ImmutableArray<UIAFItem>> retrieveResponse = await client
            .SynchronizeAsync(accessToken, archive.Name, local.List, token)
            .ConfigureAwait(false);
        if (!ResponseValidator.TryValidate(retrieveResponse, scope.ServiceProvider, out ImmutableArray<UIAFItem> items))
        {
            return new(false, retrieveResponse.Message);
        }

        await achievementService.ImportFromUIAFAsync(archive, items, ImportStrategyKind.AggressiveMerge).ConfigureAwait(false);
        return new(true, retrieveResponse.Message);
    }

    public async ValueTask<AchievementArchive?> RestoreAsync(string name, CancellationToken token = default)
    {
        using IServiceScope scope = serviceProvider.CreateScope();
        string? accessToken = await hutaoUserOptions.GetAccessTokenAsync(token).ConfigureAwait(false);
        HomaAchievementClient client = scope.ServiceProvider.GetRequiredService<HomaAchievementClient>();
        HutaoResponse<ImmutableArray<UIAFItem>> response = await client.RetrieveAsync(accessToken, name, token).ConfigureAwait(false);
        if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out ImmutableArray<UIAFItem> items))
        {
            return default;
        }

        token.ThrowIfCancellationRequested();
        return await achievementService.RestoreCloudArchiveAsync(name, items).ConfigureAwait(false);
    }

    public async ValueTask<ValueResult<bool, string>> DeleteAsync(string name, CancellationToken token = default)
    {
        using IServiceScope scope = serviceProvider.CreateScope();
        string? accessToken = await hutaoUserOptions.GetAccessTokenAsync(token).ConfigureAwait(false);
        HomaAchievementClient client = scope.ServiceProvider.GetRequiredService<HomaAchievementClient>();
        HutaoResponse response = await client.DeleteAsync(accessToken, name, token).ConfigureAwait(false);
        return response;
    }
}
