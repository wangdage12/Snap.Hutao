namespace Snap.Hutao.Web.Endpoint.Hutao;

internal interface IHomaAchievementEndpoints : IHomaRootAccess
{
    string AchievementEntries() => $"{Root}/Achievement/Entries";

    string AchievementRetrieve() => $"{Root}/Achievement/Retrieve";

    string AchievementUpload() => $"{Root}/Achievement/Upload";

    string AchievementSync() => $"{Root}/Achievement/Sync";

    string AchievementDelete() => $"{Root}/Achievement/Delete";
}
