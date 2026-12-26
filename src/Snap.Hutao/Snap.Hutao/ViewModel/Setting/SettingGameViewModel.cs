// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Snap.Hutao.Core.ExceptionService;
using Snap.Hutao.Core.Logging;
using Snap.Hutao.Core.Setting;
using Snap.Hutao.Factory.ContentDialog;
using Snap.Hutao.Factory.Picker;
using Snap.Hutao.Service;
using Snap.Hutao.Service.GachaLog.QueryProvider;
using Snap.Hutao.Service.Game;
using Snap.Hutao.Service.Game.FileSystem;
using Snap.Hutao.Service.Notification;
using System.IO;

namespace Snap.Hutao.ViewModel.Setting;

[BindableCustomPropertyProvider]
[Service(ServiceLifetime.Scoped)]
internal sealed partial class SettingGameViewModel : Abstraction.ViewModel
{
    private readonly IFileSystemPickerInteraction fileSystemPickerInteraction;
    private readonly IContentDialogFactory contentDialogFactory;
    private readonly LaunchOptions launchOptions;
    private readonly IMessenger messenger;

    [GeneratedConstructor]
    public partial SettingGameViewModel(IServiceProvider serviceProvider);

    public partial AppOptions AppOptions { get; }

    public bool ForceUsingTouchScreenWhenIntegratedTouchPresent
    {
        get => LocalSetting.Get(SettingKeys.LaunchForceUsingTouchScreen, false);
        set => LocalSetting.Set(SettingKeys.LaunchForceUsingTouchScreen, value);
    }

    [ObservableProperty]
    public partial double VideoProgress { get; set; }

    [ObservableProperty]
    public partial string VideoActionTitle { get; private set; } = SH.VideoMigrationTitle;

    [ObservableProperty]
    public partial string VideoActionDescription { get; private set; } = SH.VideoMigrationDescription;

    public void RefreshVideoAction()
    {
        GameFileSystemErrorKind result = launchOptions.TryGetGameFileSystem(nameof(RefreshVideoAction), out IGameFileSystem? game);
        if (game is not null)
        {
            using (game)
            {
                RefreshVideoAction(game);
            }
        }
        else if (result is GameFileSystemErrorKind.GamePathNullOrEmpty)
        {
            SetVideoAction(null);
        }
    }

    private void RefreshVideoAction(IGameFileSystem game)
    {
        try
        {
            SetVideoAction(VideoAssetsMigration.GetLinkTarget(Path.Combine(game.DataDirectory, VideoAssetsMigration.DirectoryName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or HutaoException)
        {
            SetVideoAction(null);
            VideoActionDescription = ex.Message;
        }
    }

    private void SetVideoAction(string? target)
    {
        VideoActionTitle = target is null ? SH.VideoMigrationTitle : SH.VideoRestoreTitle;
        VideoActionDescription = target is null ? SH.VideoMigrationDescription
            : Directory.Exists(target) ? SH.FormatVideoRestoreDescription(target) : SH.FormatVideoRestoreUnavailable(target);
    }

    [Command("MoveVideoAssetsCommand")]
    private async Task MoveVideoAssetsAsync()
    {
        if (launchOptions.GamePathEntry.Value?.Path is not { Length: > 0 } gamePath || !File.Exists(gamePath))
        {
            messenger.Send(InfoBarMessage.Warning(SH.ViewModelGameConfigurationCreateFailedGamePathNullOrEmpty));
            return;
        }

        if (GameLifeCycle.IsGameRunningRequiresMainThread())
        {
            messenger.Send(InfoBarMessage.Warning(SH.ServiceGameLaunchExecutionGameIsRunning));
            return;
        }

        if (!launchOptions.GamePathLock.TryWriterLock(nameof(MoveVideoAssetsAsync), out AsyncReaderWriterLock.Releaser releaser))
        {
            messenger.Send(InfoBarMessage.Warning(SH.ViewModelGameConfigurationCreateFailedGamePathLocked));
            return;
        }

        using IGameFileSystem game = GameFileSystem.Create(gamePath, releaser);
        try
        {
            string source = Path.Combine(game.DataDirectory, VideoAssetsMigration.DirectoryName);
            string? target = VideoAssetsMigration.GetLinkTarget(source);
            SetVideoAction(target);
            bool restore = target is not null;
            string destination;
            string confirmation;
            if (target is not null)
            {
                if (!Directory.Exists(target))
                {
                    messenger.Send(InfoBarMessage.Warning(SH.FormatVideoRestoreUnavailable(target)));
                    return;
                }

                destination = target;
                confirmation = SH.FormatVideoRestoreConfirm(target, source);
            }
            else
            {
                if (!Directory.Exists(source) || File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
                {
                    messenger.Send(InfoBarMessage.Warning(SH.FormatVideoMigrationUnavailable(source)));
                    return;
                }

                if (!fileSystemPickerInteraction.PickFolder(SH.VideoMigrationTitle).TryGetValue(out string? folder))
                {
                    return;
                }

                destination = Path.Combine(folder, VideoAssetsMigration.DirectoryName);
                if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase)
                    || new DriveInfo(Path.GetPathRoot(destination)!).DriveType != DriveType.Fixed || Path.Exists(destination))
                {
                    messenger.Send(InfoBarMessage.Warning(SH.VideoMigrationInvalid));
                    return;
                }

                confirmation = SH.FormatVideoMigrationConfirm(destination);
            }

            if (await contentDialogFactory.CreateForConfirmCancelAsync(VideoActionTitle, confirmation).ConfigureAwait(true) != ContentDialogResult.Primary)
            {
                return;
            }

            if (GameLifeCycle.IsGameRunningRequiresMainThread())
            {
                messenger.Send(InfoBarMessage.Warning(SH.ServiceGameLaunchExecutionGameIsRunning));
                return;
            }

            IProgress<double> progress = new Progress<double>(value => VideoProgress = value);
            string? backup = await Task.Run(() => restore
                ? VideoAssetsMigration.Restore(source, destination, progress.Report, CancellationToken)
                : VideoAssetsMigration.Move(source, destination, progress.Report, CancellationToken)).ConfigureAwait(true);
            if (backup is not null)
            {
                messenger.Send(InfoBarMessage.Warning(restore ? SH.FormatVideoRestoreBackup(backup) : SH.FormatVideoMigrationBackup(backup)));
            }
            else
            {
                messenger.Send(InfoBarMessage.Success(restore ? SH.FormatVideoRestoreDone(destination) : SH.FormatVideoMigrationDone(destination)));
            }
        }
        catch (OperationCanceledException) when (CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or HutaoException)
        {
            messenger.Send(InfoBarMessage.Error(VideoActionTitle, ex));
        }
        finally
        {
            VideoProgress = 0;
            RefreshVideoAction(game);
        }
    }

    [Command("DeleteGameWebCacheCommand")]
    private void DeleteGameWebCache()
    {
        SentrySdk.AddBreadcrumb(BreadcrumbFactory.CreateUI("Delete game web cache", "SettingGameViewModel.Command"));

        string? gamePath = launchOptions.GamePathEntry.Value?.Path;

        if (string.IsNullOrEmpty(gamePath))
        {
            // TODO: show message
            return;
        }

        string cacheFilePath = GachaLogQueryWebCacheProvider.GetCacheFile(gamePath);
        string? cacheFolder = Path.GetDirectoryName(cacheFilePath);

        if (!Directory.Exists(cacheFolder))
        {
            messenger.Send(InfoBarMessage.Warning(SH.FormatViewModelSettingClearWebCachePathInvalid(cacheFolder)));
            return;
        }

        try
        {
            Directory.Delete(cacheFolder, true);
            messenger.Send(InfoBarMessage.Success(SH.ViewModelSettingClearWebCacheSuccess));
        }
        catch (UnauthorizedAccessException)
        {
            messenger.Send(InfoBarMessage.Warning(SH.ViewModelSettingClearWebCacheFail));
        }
    }
}