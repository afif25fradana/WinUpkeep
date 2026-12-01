namespace WinUpkeep.Presentation.Services;

using Wpf.Ui;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;
using WinUpkeep.Core.Interfaces;

public sealed class ContentDialogConfirmationService : IDialogService
{
    private readonly IContentDialogService _contentDialogService;

    public ContentDialogConfirmationService(IContentDialogService contentDialogService)
    {
        _contentDialogService = contentDialogService ?? throw new ArgumentNullException(nameof(contentDialogService));
    }

    public async Task<bool> ConfirmAsync(
        string title,
        string message,
        string primaryButtonText = "Confirm",
        string closeButtonText = "Cancel",
        CancellationToken ct = default)
    {
        var result = await _contentDialogService.ShowSimpleDialogAsync(
            new SimpleContentDialogCreateOptions
            {
                Title = title,
                Content = message,
                PrimaryButtonText = primaryButtonText,
                CloseButtonText = closeButtonText,
                DefaultButton = ContentDialogButton.Close
            },
            ct).ConfigureAwait(true);

        return result == ContentDialogResult.Primary;
    }
}
