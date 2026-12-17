namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;

internal sealed class FakeDialogService(bool result = true) : IDialogService
{
    public bool NextResult { get; set; } = result;
    public int CallCount { get; private set; }
    public string? LastMessage { get; private set; }

    public Task<bool> ConfirmAsync(
        string title,
        string message,
        string primaryButtonText = "Confirm",
        string closeButtonText = "Cancel",
        CancellationToken ct = default)
    {
        CallCount++;
        LastMessage = message;
        return Task.FromResult(NextResult);
    }
}
