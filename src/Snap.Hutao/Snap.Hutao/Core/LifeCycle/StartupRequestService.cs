// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Snap.Hutao.Core.IO.Http;
using Snap.Hutao.Service.Notification;

namespace Snap.Hutao.Core.LifeCycle;

[Service(ServiceLifetime.Singleton)]
internal sealed partial class StartupRequestService
{
    private readonly IInfoBarService infoBarService;
    private readonly ILogger<StartupRequestService> logger;
    private readonly IMessenger messenger;
    private readonly ITaskContext taskContext;

    [GeneratedConstructor]
    public partial StartupRequestService(IServiceProvider serviceProvider);

    public async ValueTask RunAsync(string message, Func<CancellationToken, ValueTask<bool>> request, CancellationToken token = default)
    {
        if (!await TryRequestAsync(token).ConfigureAwait(false) && !token.IsCancellationRequested)
        {
            NotifyFailure(message, TryRequestAsync, token);
        }

        async ValueTask<bool> TryRequestAsync(CancellationToken cancellationToken)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HutaoHosts.RequestBudget);
            try
            {
                return await request(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                logger.LogDebug("A startup request was canceled: {Message}", message);
                return false;
            }
        }
    }

    public ICommand NotifyFailure(string message, Func<CancellationToken, ValueTask<bool>> retry, CancellationToken token = default)
    {
        AsyncRelayCommand command = null!;
        command = new(RetryAsync);
        messenger.Send(new InfoBarMessage
        {
            Severity = InfoBarSeverity.Warning,
            Title = SH.CoreStartupRequestFailed,
            Message = message,
            ActionButtonContent = SH.CoreStartupRequestRetry,
            ActionButtonCommand = command,
        });

        return command;

        async Task RetryAsync()
        {
            if (token.IsCancellationRequested || !await retry(token).ConfigureAwait(false))
            {
                return;
            }

            Dismiss(command);
        }
    }

    public void Dismiss(ICommand command)
    {
        DismissAsync().SafeForget();

        async Task DismissAsync()
        {
            await taskContext.SwitchToMainThreadAsync();
            InfoBarOptions? notification = infoBarService.Collection.FirstOrDefault(item => item.ActionButtonCommand == command);
            if (notification is not null)
            {
                infoBarService.Collection.Remove(notification);
            }
        }
    }

}
