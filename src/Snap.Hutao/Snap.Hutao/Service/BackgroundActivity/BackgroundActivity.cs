// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Mvvm.ComponentModel;

namespace Snap.Hutao.Service.BackgroundActivity;

internal sealed partial class BackgroundActivity : ObservableObject
{
    public BackgroundActivity(string title, string description)
    {
        Title = title;
        Description = description;
    }

    [ObservableProperty]
    public partial string Title { get; private set; }

    [ObservableProperty]
    public partial string Description { get; private set; }

    [ObservableProperty]
    public partial bool IsCompletedSuccessfully { get; private set; } = true;

    [ObservableProperty]
    public partial bool IsFaulted { get; private set; }

    [ObservableProperty]
    public partial bool HasProgress { get; private set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; private set; }

    [ObservableProperty]
    public partial double ProgressValue { get; private set; }

    [ObservableProperty]
    public partial int NotifyToken { get; private set; }

    public async ValueTask UpdateAsync(ITaskContext taskContext, string description, bool isCompletedSuccessfully, bool isFaulted, bool hasProgress, bool isIndeterminate, double? progressValue = null)
    {
        await taskContext.SwitchToMainThreadAsync();

        SetState(description, isCompletedSuccessfully, isFaulted, hasProgress, isIndeterminate, progressValue);
    }

    public void Update(ITaskContext taskContext, string description, bool isCompletedSuccessfully, bool isFaulted, bool hasProgress, bool isIndeterminate, double? progressValue = null, CancellationToken token = default)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        taskContext.InvokeOnMainThread(() =>
        {
            if (!token.IsCancellationRequested)
            {
                SetState(description, isCompletedSuccessfully, isFaulted, hasProgress, isIndeterminate, progressValue);
            }
        });
    }

    public async ValueTask NotifyAsync(ITaskContext taskContext)
    {
        await taskContext.SwitchToMainThreadAsync();
        NotifyToken++;
    }

    private void SetState(string description, bool isCompletedSuccessfully, bool isFaulted, bool hasProgress, bool isIndeterminate, double? progressValue)
    {
        Description = description;
        IsCompletedSuccessfully = isCompletedSuccessfully;
        IsFaulted = isFaulted;
        HasProgress = hasProgress;
        IsIndeterminate = isIndeterminate;
        if (progressValue is double value)
        {
            ProgressValue = value;
        }
    }
}
