using Snap.Hutao.Model.Entity;
using Snap.Hutao.Web.Hutao.Achievement;
using Snap.Hutao.Web.Hutao.Response;
using System.Collections.Immutable;

namespace Snap.Hutao.Service.Achievement;

internal interface IAchievementHutaoCloudService
{
    ValueTask<HutaoResponse<ImmutableArray<AchievementEntry>>> GetEntriesAsync(CancellationToken token = default);

    ValueTask<ValueResult<bool, string>> UploadAsync(AchievementArchive archive, CancellationToken token = default);

    ValueTask<ValueResult<bool, string>> SynchronizeAsync(AchievementArchive archive, CancellationToken token = default);

    ValueTask<AchievementArchive?> RestoreAsync(string name, CancellationToken token = default);

    ValueTask<ValueResult<bool, string>> DeleteAsync(string name, CancellationToken token = default);
}
