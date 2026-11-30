namespace WinUpkeep.Tests.Fakes;

public sealed class CollectingProgress<T> : IProgress<T>
{
    public List<T> Items { get; } = new();

    public void Report(T value) => Items.Add(value);
}
