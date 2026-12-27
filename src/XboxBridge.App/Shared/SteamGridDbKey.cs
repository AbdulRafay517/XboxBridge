using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;

namespace XboxBridge.App.Shared;

// Saves and checks the API key. It never keeps the key itself, only whether there is one.
public sealed partial class SteamGridDbKey(StateStore state, HttpClient http, ILogger<SteamGridDbKey> log) : ObservableObject
{
    private const string TestSearch = "Portal";

    private readonly LatestOnly _tests = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(CanTest))]
    public partial bool HasKey { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(CanSaveTyped))]
    public partial bool CanSave { get; private set; }

    // Whether the box has text, not the text itself.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveTyped), nameof(CanTest))]
    public partial bool IsTyped { get; set; }

    public bool CanSaveTyped => CanSave && IsTyped;

    public bool CanTest => HasKey || IsTyped;

    public bool CanRemove => HasKey && CanSave;

    [ObservableProperty]
    public partial bool IsTesting { get; private set; }

    [ObservableProperty]
    public partial Notice? Result { get; private set; }

    public async Task LoadAsync()
    {
        try
        {
            bool isUnreadable = await Task.Run(() => state is { Current.ProtectedApiKey: not null, ApiKey: null });
            await ShowAsync();
            Result = isUnreadable
                ? new Notice(NoticeKind.Warning, "The saved key can't be read on this Windows account. Enter it again.")
                : null;
        }
        catch (Exception e)
        {
            Report(e, "Reading the API key");
        }
    }

    public void Tell(Notice? notice) => Result = notice;

    // The result belongs to what was typed before.
    public void ForgetResult()
    {
        _tests.Cancel();
        IsTesting = false;
        Result = null;
    }

    // False when there is nothing to save or it could not be saved; the result then says why.
    public async Task<bool> SaveAsync(string typed)
    {
        ForgetResult();
        if (string.IsNullOrWhiteSpace(typed))
        {
            return false;
        }

        return await ChangeAsync(typed, "The key was saved.");
    }

    public Task RemoveAsync()
    {
        ForgetResult();
        return ChangeAsync(null, "The key was removed.");
    }

    // Tries what was typed, or the saved key if nothing was.
    public async Task TestAsync(string typed)
    {
        ForgetResult();
        IsTesting = true;
        bool isTyped = !string.IsNullOrWhiteSpace(typed);
        SteamGridDbProvider site = new(http, () => isTyped ? typed : state.ApiKey);
        await _tests.RunAsync(
            ct => Task.Run(() => AskAsync(site, isTyped, ct), ct),
            (result, _) =>
            {
                Result = result;
                IsTesting = false;
                return Task.CompletedTask;
            });
    }

    private async Task<Notice> AskAsync(SteamGridDbProvider site, bool isTyped, CancellationToken ct)
    {
        try
        {
            // A reply without games did not come from SteamGridDB, but perhaps from a network's sign-in page.
            return (await site.SearchAsync(TestSearch, ct)).Count > 0
                ? new Notice(NoticeKind.Success, isTyped ? "This key works. Save it to use it." : "This key works.")
                : Unreachable();
        }
        catch (InvalidApiKeyException)
        {
            return new Notice(NoticeKind.Error, "SteamGridDB rejected this key. Copy it again from your SteamGridDB preferences.");
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            log.LogFailure(e, "Testing the API key");
            return e is IOException or UnauthorizedAccessException
                ? new Notice(NoticeKind.Error, ProblemMessages.Describe(e))
                : Unreachable();
        }
    }

    private static Notice Unreachable() =>
        new(NoticeKind.Warning, "Couldn't reach SteamGridDB. Check your internet connection, then try again.");

    private async Task<bool> ChangeAsync(string? key, string done)
    {
        try
        {
            if (await Task.Run(() => state.IsReadOnly))
            {
                Result = new Notice(NoticeKind.Error, ProblemMessages.Describe(new StateReadOnlyException()));
                return false;
            }

            await Task.Run(() => state.ApiKey = key);
            await ShowAsync();
            Result = new Notice(NoticeKind.Success, done);
            return true;
        }
        catch (Exception e)
        {
            Report(e, "Saving the API key");
            return false;
        }
    }

    private async Task ShowAsync() =>
        (HasKey, CanSave) = await Task.Run(() => (state.ApiKey is not null, !state.IsReadOnly));

    private void Report(Exception e, string action)
    {
        log.LogFailure(e, action);
        Result = new Notice(NoticeKind.Error, ProblemMessages.Describe(e));
    }
}
