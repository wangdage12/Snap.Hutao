namespace Snap.Hutao.ViewModel.Achievement;

internal sealed class AchievementCloudEntryViewModel(string name, int itemCount, ICommand? restore, ICommand delete)
{
    public string Name { get; } = name;

    public int ItemCount { get; } = itemCount;

    public ICommand? RestoreCommand { get; } = restore;

    public ICommand DeleteCommand { get; } = delete;
}
