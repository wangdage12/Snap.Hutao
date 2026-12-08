using Microsoft.UI.Xaml.Controls;
using Snap.Hutao.Factory.ContentDialog;
using Snap.Hutao.Model.Entity;
using Snap.Hutao.Service.Achievement;
using Snap.Hutao.Service.Hutao;
using Snap.Hutao.Service.Navigation;
using Snap.Hutao.Service.Notification;
using Snap.Hutao.UI.Xaml.View.Page;
using Snap.Hutao.Web.Hutao.Achievement;
using Snap.Hutao.Web.Hutao;
using Snap.Hutao.Web.Hutao.Response;
using Snap.Hutao.Web.Response;
using System.Collections.Immutable;
using Windows.System;

namespace Snap.Hutao.ViewModel.Achievement;

[BindableCustomPropertyProvider]
[Service(ServiceLifetime.Scoped)]
internal sealed partial class AchievementCloudViewModel : Abstraction.ViewModel
{
    private readonly IAchievementHutaoCloudService cloudService;
    private readonly HutaoUserOptions hutaoUserOptions;
    private readonly IContentDialogFactory contentDialogFactory;
    private readonly INavigationService navigationService;
    private readonly ITaskContext taskContext;
    private readonly IMessenger messenger;
    private readonly IServiceProvider serviceProvider;

    [GeneratedConstructor]
    public partial AchievementCloudViewModel(IServiceProvider serviceProvider);

    public IReadOnlyList<AchievementCloudEntryViewModel> Entries { get; private set => SetProperty(ref field, value); } = [];

    public bool HasNoEntries { get; private set => SetProperty(ref field, value); }

    public partial HutaoUserOptions Options { get; }

    [Command("OpenWebCommand")]
    private async Task OpenWebAsync()
    {
        string? accessToken = await hutaoUserOptions.GetAccessTokenAsync(CancellationToken).ConfigureAwait(false);
        if (accessToken is null)
        {
            return;
        }

        using IServiceScope scope = serviceProvider.CreateScope();
        HutaoPassportClient passportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
        HutaoResponse<WebLoginCode> response = await passportClient
            .CreateWebLoginCodeAsync(accessToken, "achievement", CancellationToken)
            .ConfigureAwait(false);
        if (ResponseValidator.TryValidate(response, messenger, out WebLoginCode? result) && result is not null)
        {
            await Launcher.LaunchUriAsync(new Uri(result.Url));
        }
    }

    internal ICommand? RestoreCommand { get; set; }

    protected override async ValueTask<bool> LoadOverrideAsync(CancellationToken token)
    {
        IsInitialized = false;
        Entries = [];
        HasNoEntries = false;
        await hutaoUserOptions.WaitUserInfoInitializationAsync().ConfigureAwait(false);
        await hutaoUserOptions.GetIsHutaoCloudAllowedAsync(token).ConfigureAwait(false);
        await RefreshEntriesAsync(token).ConfigureAwait(false);
        return true;
    }

    [Command("NavigateToPassportCommand")]
    private async Task NavigateToPassportAsync()
    {
        await navigationService.NavigateAsync<HutaoPassportPage>(NavigationExtraData.Default, true).ConfigureAwait(false);
    }

    [Command("UploadCommand")]
    private async Task UploadAsync(AchievementArchive? archive)
    {
        if (archive is null)
        {
            return;
        }

        ContentDialog dialog = await contentDialogFactory
            .CreateForIndeterminateProgressAsync(SH.ViewModelGachaLogUploadToHutaoCloudProgress)
            .ConfigureAwait(false);
        ValueResult<bool, string> result;
        using (await contentDialogFactory.BlockAsync(dialog).ConfigureAwait(false))
        {
            result = await cloudService.UploadAsync(archive, CancellationToken).ConfigureAwait(false);
        }

        messenger.Send(result.IsOk ? InfoBarMessage.Success(result.Value) : InfoBarMessage.Warning(result.Value));
        if (result.IsOk)
        {
            await RefreshEntriesAsync(CancellationToken).ConfigureAwait(false);
        }
    }

    internal async ValueTask<bool> SynchronizeAsync(AchievementArchive archive)
    {
        ContentDialog dialog = await contentDialogFactory
            .CreateForIndeterminateProgressAsync(SH.ViewModelAchievementCloudSyncProgress)
            .ConfigureAwait(false);
        ValueResult<bool, string> result;
        using (await contentDialogFactory.BlockAsync(dialog).ConfigureAwait(false))
        {
            result = await cloudService.SynchronizeAsync(archive, CancellationToken).ConfigureAwait(false);
        }

        messenger.Send(result.IsOk ? InfoBarMessage.Success(result.Value) : InfoBarMessage.Warning(result.Value));
        if (result.IsOk)
        {
            await RefreshEntriesAsync(CancellationToken).ConfigureAwait(false);
        }

        return result.IsOk;
    }

    internal async ValueTask<AchievementArchive?> RestoreAsync(string name)
    {
        ContentDialog dialog = await contentDialogFactory
            .CreateForIndeterminateProgressAsync(SH.ViewModelAchievementCloudRestoreProgress)
            .ConfigureAwait(false);
        AchievementArchive? archive;
        using (await contentDialogFactory.BlockAsync(dialog).ConfigureAwait(false))
        {
            archive = await cloudService.RestoreAsync(name, CancellationToken).ConfigureAwait(false);
        }

        if (archive is not null)
        {
            messenger.Send(InfoBarMessage.Success(SH.ViewPageAchievementCloudRestoreSuccess));
        }

        return archive;
    }

    [Command("DeleteCommand")]
    private async Task DeleteAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        ContentDialogResult confirmation = await contentDialogFactory
            .CreateForConfirmCancelAsync(SH.ViewModelAchievementCloudDeleteTitle, SH.FormatViewModelAchievementCloudDeleteContent(name))
            .ConfigureAwait(false);
        if (confirmation is not ContentDialogResult.Primary)
        {
            return;
        }

        ValueResult<bool, string> result = await cloudService.DeleteAsync(name, CancellationToken).ConfigureAwait(false);
        messenger.Send(result.IsOk ? InfoBarMessage.Success(result.Value) : InfoBarMessage.Warning(result.Value));
        if (result.IsOk)
        {
            await RefreshEntriesAsync(CancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask RefreshEntriesAsync(CancellationToken token)
    {
        await taskContext.SwitchToMainThreadAsync();
        HasNoEntries = false;
        if (!hutaoUserOptions.IsHutaoCloudAllowed)
        {
            return;
        }

        try
        {
            HutaoResponse<ImmutableArray<AchievementEntry>> response = await cloudService.GetEntriesAsync(token).ConfigureAwait(false);
            if (!ResponseValidator.TryValidate(response, messenger, out ImmutableArray<AchievementEntry> entries))
            {
                return;
            }

            if (entries.IsDefault)
            {
                messenger.Send(InfoBarMessage.Warning(SH.ViewPageAchievementCloudEntriesInvalid));
                return;
            }

            ICommand deleteCommand = DeleteCommand;
            AchievementCloudEntryViewModel[] collection = entries
                .Select(entry => new AchievementCloudEntryViewModel(entry.Name, entry.ItemCount, RestoreCommand, deleteCommand))
                .ToArray();
            await taskContext.SwitchToMainThreadAsync();
            if (hutaoUserOptions.IsHutaoCloudAllowed)
            {
                Entries = collection;
                HasNoEntries = collection.Length == 0;
            }
        }
        catch (ObjectDisposedException)
        {
            // Ignore requests that finish after the view has been disposed.
        }
    }
}
