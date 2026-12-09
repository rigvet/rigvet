using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels.Storage;

/// <summary>
/// The last gate before a destructive step: a summary of what will be lost, a typed confirmation (size or label), then a
/// <see cref="Confirmation.CountdownSeconds"/>-second countdown that can still be cancelled. Shown inline on the page.
/// </summary>
public sealed partial class DestructiveConfirmViewModel : ObservableObject
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private Func<string?, bool> _matches = _ => false;
    private TaskCompletionSource<bool>? _answer;
    private CancellationTokenSource? _countdown;

    public DestructiveConfirmViewModel() : this(Task.Delay)
    {
    }

    /// <param name="delay">Injectable for tests.</param>
    public DestructiveConfirmViewModel(Func<TimeSpan, CancellationToken, Task> delay) => _delay = delay;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Prompt))]
    public partial string ExpectedText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(CanConfirm))]
    public partial string? Typed { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(CanConfirm), nameof(CountdownText))]
    public partial bool IsCountingDown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountdownText))]
    public partial int SecondsLeft { get; set; }

    /// <summary>Text of the red button, e.g. "Erase disk".</summary>
    [ObservableProperty]
    public partial string ActionText { get; set; } = "";

    public string Prompt => Localizer.Instance.Format("Confirm_TypePrompt", ExpectedText);

    public string CountdownText => IsCountingDown ? Localizer.Instance.Format("Confirm_StartsIn", SecondsLeft) : "";

    public bool CanConfirm => !IsCountingDown && _matches(Typed);

    /// <summary>Shows the panel and waits: true once the countdown ran out, false if cancelled.</summary>
    /// <param name="matches">Usually <c>t =&gt; Confirmation.Matches(t, disk)</c>.</param>
    public Task<bool> AskAsync(string summary, string expectedText, string actionText, Func<string?, bool> matches)
    {
        Cancel();
        _matches = matches;
        Summary = summary;
        ExpectedText = expectedText;
        ActionText = actionText;
        Typed = "";
        SecondsLeft = Confirmation.CountdownSeconds;
        IsCountingDown = false;
        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        IsOpen = true;
        return _answer.Task;
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (!_matches(Typed))
        {
            return;
        }

        _countdown = new CancellationTokenSource();
        var token = _countdown.Token;
        IsCountingDown = true;
        try
        {
            for (var s = Confirmation.CountdownSeconds; s > 0; s--)
            {
                SecondsLeft = s;
                await _delay(TimeSpan.FromSeconds(1), token);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        IsCountingDown = false;
        IsOpen = false;
        _answer?.TrySetResult(true);
    }

    [RelayCommand]
    public void Cancel()
    {
        _countdown?.Cancel();
        _countdown?.Dispose();
        _countdown = null;
        IsCountingDown = false;
        IsOpen = false;
        _answer?.TrySetResult(false);
    }
}
