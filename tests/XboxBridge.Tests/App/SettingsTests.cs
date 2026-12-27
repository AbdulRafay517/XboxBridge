using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.App.Features.FirstRun;
using XboxBridge.App.Features.Settings;
using XboxBridge.App.Shared;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;

namespace XboxBridge.Tests.App;

[TestClass]
public sealed class SettingsTests
{
    private const string Key = "test-key-123";
    private const string Found = """{"success":true,"data":[{"id":7,"name":"Portal"}]}""";

    private readonly AppFixture _app = new();
    private readonly SettingsViewModel _view;
    private FakeHttp _http = new(_ => FakeHttp.Json(Found));

    public SettingsTests() => _view = new SettingsViewModel(
        _app.Library, _app.State, _app.XboxApp, _app.Work, _app.Time, _app.Tell, NullLogger<SettingsViewModel>.Instance);

    [TestCleanup]
    public void DeleteTree() => _app.Dispose();

    private async Task<SteamGridDbKey> LoadKeyAsync(StateStore? state = null)
    {
        SteamGridDbKey key = new(state ?? _app.State, new HttpClient(_http), NullLogger<SteamGridDbKey>.Instance);
        await key.LoadAsync();
        return key;
    }

    private void WriteState(string content)
    {
        Directory.CreateDirectory(_app.StateFolder);
        File.WriteAllText(Path.Combine(_app.StateFolder, "state.json"), content);
    }

    [TestMethod]
    public async Task Key_IsSavedTrimmed_AndRemoved()
    {
        SteamGridDbKey key = await LoadKeyAsync();
        Assert.IsFalse(key.HasKey);
        Assert.IsFalse(await key.SaveAsync("  "));

        Assert.IsTrue(await key.SaveAsync($" {Key}\r\n"));
        Assert.IsTrue(key.HasKey);
        Assert.AreEqual(Key, _app.State.ApiKey);
        Assert.DoesNotContain(Key, key.Result!.Text);

        await key.RemoveAsync();
        Assert.IsFalse(key.HasKey);
        Assert.IsNull(_app.State.ApiKey);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK, Found, NoticeKind.Success, "This key works")]
    [DataRow(HttpStatusCode.Unauthorized, "{}", NoticeKind.Error, "SteamGridDB rejected this key")]
    [DataRow(HttpStatusCode.InternalServerError, "", NoticeKind.Warning, "Couldn't reach SteamGridDB")]
    [DataRow(HttpStatusCode.OK, "<html>a hotel's sign-in page</html>", NoticeKind.Warning, "Couldn't reach SteamGridDB")]
    public async Task TestKey_SaysWhatItFound(HttpStatusCode status, string body, NoticeKind kind, string text)
    {
        _http = new FakeHttp(_ => FakeHttp.Json(body, status));
        SteamGridDbKey key = await LoadKeyAsync();

        await key.TestAsync($" {Key} ");

        Assert.AreEqual(kind, key.Result?.Kind);
        Assert.StartsWith(text, key.Result!.Text);
        Assert.AreEqual(Key, Assert.ContainsSingle(_http.Requests).Headers.Authorization?.Parameter);
        Assert.IsNull(_app.State.ApiKey);
        Assert.IsFalse(key.IsTesting);
    }

    [TestMethod]
    public async Task TestKey_Offline_SaysSo()
    {
        _http = new FakeHttp(_ => throw new HttpRequestException("offline"));
        SteamGridDbKey key = await LoadKeyAsync();

        await key.TestAsync(Key);

        Assert.StartsWith("Couldn't reach SteamGridDB", key.Result!.Text);
    }

    [TestMethod]
    public async Task TestKey_NothingTyped_UsesTheSavedOne()
    {
        _app.State.ApiKey = Key;
        SteamGridDbKey key = await LoadKeyAsync();

        await key.TestAsync("");

        Assert.AreEqual(Key, Assert.ContainsSingle(_http.Requests).Headers.Authorization?.Parameter);
        Assert.AreEqual("This key works.", key.Result?.Text);
    }

    [TestMethod]
    public async Task Key_NewerState_CannotBeSaved()
    {
        WriteState("""{"version":2}""");
        SteamGridDbKey key = await LoadKeyAsync(new StateStore(_app.StateFolder));

        Assert.IsFalse(key.CanSave);
        Assert.IsFalse(await key.SaveAsync(Key));
        Assert.AreEqual(NoticeKind.Error, key.Result?.Kind);
    }

    [TestMethod]
    public async Task Key_ThatCannotBeRead_AsksForItAgain()
    {
        WriteState("""{"version":1,"protectedApiKey":"AQIDBA=="}""");

        SteamGridDbKey key = await LoadKeyAsync();

        Assert.IsFalse(key.HasKey);
        Assert.Contains("again", key.Result!.Text);
    }

    [TestMethod]
    public async Task Key_SavingFails_IsReported()
    {
        SteamGridDbKey key = await LoadKeyAsync();
        Directory.CreateDirectory(Path.Combine(_app.StateFolder, "state.json", "blocks the file"));

        Assert.IsFalse(await key.SaveAsync(Key));

        Assert.AreEqual(NoticeKind.Error, key.Result?.Kind);
    }

    [TestMethod]
    public async Task Folders_AreSaved_WithoutRepeats_AndMissingOnesMarked()
    {
        string missing = Path.Combine(_app.Root, "missing");
        await _app.Folders.AddAsync(_app.Root);
        await _app.Folders.AddAsync(_app.Root.ToUpperInvariant() + @"\");
        await _app.Folders.AddAsync(missing);

        CollectionAssert.AreEqual(
            new[] { new GameFolder(_app.Root, false), new GameFolder(missing, true) }, _app.Folders.Items.ToArray());
        CollectionAssert.AreEqual(new[] { _app.Root, missing }, _app.State.Current.Folders.ToArray());

        await _app.Folders.RemoveAsync(_app.Root);
        CollectionAssert.AreEqual(new[] { missing }, _app.State.Current.Folders.ToArray());
    }

    [TestMethod]
    public async Task Backups_AreNewestFirst_WithTheNumberOfGames_AndUnreadableOnesMarked()
    {
        await _app.AddOursAsync("Portal");
        _app.Time.Now += TimeSpan.FromMinutes(1);
        await _app.AddOursAsync("Braid");
        _app.Time.Now += TimeSpan.FromMinutes(1);
        await _app.AddOursAsync("Doom");
        File.WriteAllText(_app.Library.Backups()[1].File, "{");

        await _view.LoadAsync();

        CollectionAssert.AreEqual(
            new[] { "2 games", "This backup can't be read" }, _view.Backups.Select(backup => backup.Detail).ToArray());
        CollectionAssert.AreEqual(new[] { true, false }, _view.Backups.Select(backup => backup.CanRestore).ToArray());
        Assert.IsFalse(_view.HasNoBackups);
    }

    [TestMethod]
    public void BackupName_IsAFriendlyLocalDate()
    {
        CultureInfo english = CultureInfo.GetCultureInfo("en-GB");
        DateTimeOffset now = new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero); // already the 28th at +5
        TimeZoneInfo zone = _app.Time.LocalTimeZone;

        Assert.AreEqual("Today, 00:30:05", BackupRow.NameFor(new(2026, 12, 27, 19, 30, 5, TimeSpan.Zero), now, zone, english));
        Assert.AreEqual("Yesterday, 23:30:00", BackupRow.NameFor(new(2026, 12, 27, 18, 30, 0, TimeSpan.Zero), now, zone, english));
        Assert.AreEqual("Sunday, 20 December 2026, 12:00:00", BackupRow.NameFor(new(2026, 12, 20, 7, 0, 0, TimeSpan.Zero), now, zone, english));
    }

    [TestMethod]
    public async Task Restore_PreviewsBothWays_ThenBringsTheLibraryBack()
    {
        await _app.AddOursAsync("Portal");
        Guid portal = _app.Library.Read().Entries[0].Id;
        _app.Time.Now += TimeSpan.FromMinutes(1);
        await _app.Games.RemoveAsync(portal, CancellationToken.None);
        _app.Time.Now += TimeSpan.FromMinutes(1);
        await _app.AddOursAsync("Doom");
        await _view.LoadAsync();
        BackupRow backup = _view.Backups.Single(row => row.Detail == "1 game");

        RestorePreview? preview = await _view.PreviewAsync(backup);
        Assert.AreEqual("Portal", Assert.ContainsSingle(preview!.ComingBack).Title);
        Assert.AreEqual("Doom", Assert.ContainsSingle(preview.Disappearing).Title);

        await _view.RestoreAsync(backup);

        Assert.AreEqual("Portal", Assert.ContainsSingle(_app.Library.Read().Entries).Title);
        Assert.AreEqual(NoticeKind.Success, _app.LastNotice?.Kind);
        Assert.AreEqual(NoticeAction.RestartXboxApp, _app.LastNotice?.Action);
        Assert.HasCount(3, _view.Backups); // the library from before the restore is there now
        Assert.IsTrue(_view.CanRestore);
    }

    [TestMethod]
    public async Task Restore_BackupIsGone_IsReported()
    {
        await _app.AddOursAsync("Portal");
        _app.Time.Now += TimeSpan.FromMinutes(1);
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        BackupRow backup = _view.Backups[0];
        File.Delete(backup.Backup.File);

        Assert.IsNull(await _view.PreviewAsync(backup));
        Assert.AreEqual(NoticeKind.Error, _app.LastNotice?.Kind);
        Assert.IsTrue(_view.HasNoBackups);
    }

    [TestMethod]
    public async Task TwoPictures_IsOnAtFirst_IsRemembered_AndOffersToUpdate()
    {
        await _view.LoadAsync();
        Assert.IsTrue(_view.UsesTwoPictures);

        await _view.UseTwoPicturesAsync(false);
        Assert.IsNull(_app.LastNotice); // no games yet, so nothing to update
        Assert.IsFalse(_app.State.Current.IsPictureHintDone);

        await _app.AddOursAsync("Portal");
        await _view.UseTwoPicturesAsync(true);
        Assert.AreEqual(NoticeAction.UpdatePictures, _app.LastNotice?.Action);
        Assert.IsTrue(_app.State.Current.IsPictureHintDone); // it would say the same again

        await _view.UseTwoPicturesAsync(false);
        SettingsViewModel later = new(
            _app.Library, new StateStore(_app.StateFolder), _app.XboxApp, _app.Work, _app.Time, _app.Tell, NullLogger<SettingsViewModel>.Instance);
        await later.LoadAsync();
        Assert.IsFalse(later.UsesTwoPictures);
    }

    [TestMethod]
    public async Task TwoPictures_CannotBeSaved_GoesBack()
    {
        await _view.LoadAsync();
        Directory.CreateDirectory(Path.Combine(_app.StateFolder, "state.json", "blocks the file"));
        List<string?> changed = [];
        _view.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await _view.UseTwoPicturesAsync(false);

        Assert.IsTrue(_view.UsesTwoPictures);
        Assert.Contains(nameof(SettingsViewModel.UsesTwoPictures), changed);
        Assert.AreEqual(NoticeKind.Error, _app.LastNotice?.Kind);
    }

    [TestMethod]
    public async Task Restart_ReportsHowItWent()
    {
        await _app.XboxApp.RestartAsync();
        Assert.AreEqual(NoticeKind.Success, _app.LastNotice?.Kind);
        Assert.AreEqual(1, _app.Xbox.OpenCount);

        _app.Xbox.Closes = false;
        await _app.XboxApp.RestartAsync();
        Assert.AreEqual(NoticeKind.Error, _app.LastNotice?.Kind);
    }

    [TestMethod]
    public async Task FirstRun_IsAskedOnce_AndOnlyWithoutFolders()
    {
        FirstRunViewModel first = new(_app.State, _app.Tell, NullLogger<FirstRunViewModel>.Instance);
        Assert.IsTrue(await first.IsNeededAsync());

        await _app.Folders.AddAsync(_app.Root);
        Assert.IsFalse(await first.IsNeededAsync());
        await _app.Folders.RemoveAsync(_app.Root);

        await first.FinishAsync();
        Assert.IsFalse(await first.IsNeededAsync());
        Assert.IsTrue(new StateStore(_app.StateFolder).Current.IsFirstRunDone);
    }

    [TestMethod]
    public async Task FirstRun_NewerState_IsNotAsked()
    {
        WriteState("""{"version":2}""");

        FirstRunViewModel first = new(new StateStore(_app.StateFolder), _app.Tell, NullLogger<FirstRunViewModel>.Instance);

        Assert.IsFalse(await first.IsNeededAsync());
    }

    [TestMethod]
    public async Task Buttons_FollowWhatIsTypedAndSaved()
    {
        SteamGridDbKey key = await LoadKeyAsync();
        Assert.IsFalse(key.CanTest || key.CanSaveTyped || key.CanRemove);

        key.IsTyped = true;
        Assert.IsTrue(key.CanTest && key.CanSaveTyped);
        await key.SaveAsync(Key);
        await key.RemoveAsync();
        Assert.IsTrue(key.CanTest); // still typed

        key.IsTyped = false;
        Assert.IsFalse(key.CanTest || key.CanSaveTyped);
        await key.SaveAsync(Key);
        Assert.IsTrue(key.CanTest && key.CanRemove);
    }

    [TestMethod]
    public async Task FolderMessages_GoToTheDialogThatIsOpen()
    {
        List<Notice?> inDialog = [];
        _app.Folders.TellInstead = inDialog.Add;
        await _app.Folders.AddAsync(_app.Root);
        await _app.Folders.AddAsync(_app.Root);

        Assert.AreEqual("That folder is already in the list.", Assert.ContainsSingle(inDialog)?.Text);
        Assert.IsEmpty(_app.Notices);

        _app.Folders.TellInstead = null;
        await _app.Folders.AddAsync(_app.Root);
        Assert.HasCount(1, _app.Notices);
    }
}
