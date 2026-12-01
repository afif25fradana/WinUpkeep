namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;

internal sealed class FakeDialogService(bool result = true) : IDialogService
{
    public bool NextResult { get; set; } = result;
    public int CallCount { get; private set; }
    public string? LastTitle { get; private set; }
    public string? LastMessage { get; private set; }
    public string? LastPrimaryButtonText { get; private set; }
    public string? LastCloseButtonText { get; private set; }

    public Task<bool> ConfirmAsync(
        string title,
        string message,
        string primaryButtonText = "Confirm",
        string closeButtonText = "Cancel",
        CancellationToken ct = default)
    {
        CallCount++;
        LastTitle = title;
        LastMessage = message;
        LastPrimaryButtonText = primaryButtonText;
        LastCloseButtonText = closeButtonText;
        return Task.FromResult(NextResult);
    }
}
