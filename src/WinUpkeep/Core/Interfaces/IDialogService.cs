namespace WinUpkeep.Core.Interfaces;

public interface IDialogService
{
    Task<bool> ConfirmAsync(
        string title,
        string message,
        string primaryButtonText = "Confirm",
        string closeButtonText = "Cancel",
        CancellationToken ct = default);
}
