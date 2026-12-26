// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI.Behaviors;
using JetBrains.Annotations;
using Microsoft.UI.Xaml;
using Snap.Hutao.Service.Metadata;
using Snap.Hutao.UI.Content;
using Snap.Hutao.UI.Input;

namespace Snap.Hutao.UI.Xaml.Behavior;

[UsedImplicitly]
[DependencyProperty<ICommand>("Command")]
[DependencyProperty<object>("CommandParameter")]
internal sealed partial class InvokeCommandOnLoadedBehavior : BehaviorBase<UIElement>
{
    private bool executed;
    private IMessenger? messenger;
    private long loadedVersion;

    public bool ReloadOnMetadataChange { get; set; }

    protected override void OnAttached()
    {
        base.OnAttached();

        // FrameworkElement in a ItemsRepeater gets attached twice
        if (AssociatedObject is FrameworkElement { IsLoaded: true })
        {
            TryExecuteCommand();
        }
    }

    protected override void OnAssociatedObjectLoaded()
    {
        TryExecuteCommand();
    }

    private void TryExecuteCommand()
    {
        if (AssociatedObject is null)
        {
            return;
        }

        if (ReloadOnMetadataChange && AssociatedObject.XamlRoot.XamlContext()?.ServiceProvider is { } services)
        {
            if (messenger is null)
            {
                messenger = services.GetRequiredService<IMessenger>();
                Microsoft.UI.Dispatching.DispatcherQueue dispatcher = AssociatedObject.DispatcherQueue;
                messenger.Register<InvokeCommandOnLoadedBehavior, MetadataUpdatedMessage>(this, (behavior, message) =>
                    dispatcher.TryEnqueue(() => behavior.ReloadAsync(message.Version).SafeForget()));
            }

            // Cached pages may have been off screen when the update arrived.
            ReloadAsync(services.GetRequiredService<IMetadataService>().CacheVersion).SafeForget();
        }
        else if (!executed)
        {
            executed = Command.TryExecute(CommandParameter);
        }
    }

    private async Task ReloadAsync(long version)
    {
        if (executed && version <= loadedVersion)
        {
            return;
        }

        if (Command is IAsyncRelayCommand { ExecutionTask: { IsCompleted: false } running })
        {
            await running.ConfigureAwait(true);
        }

        if (AssociatedObject is FrameworkElement { IsLoaded: true }
            && (!executed || version > loadedVersion) && Command.TryExecute(CommandParameter))
        {
            executed = true;
            loadedVersion = version;
        }
    }
}