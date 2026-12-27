using System.ComponentModel;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Shared;

public static class ProblemMessages
{
    public const string Unknown =
        "Something went wrong, and the last action may not have finished. If it keeps happening, restart XboxBridge.";

    public static string Describe(Exception problem) => problem switch
    {
        LibraryException library => Describe(library.Problem),
        DuplicateGameException duplicate =>
            $"\u201C{duplicate.ExistingTitle}\u201D already uses this program with these arguments. Change the arguments, or edit that game instead.",
        GameGoneException => "That game is no longer in the Xbox library, so there is nothing to change.",
        StateReadOnlyException =>
            "A newer version of XboxBridge saved your settings, so this version can't make this change. Install the newest version.",
        InvalidApiKeyException => "SteamGridDB did not accept your API key. Check the key in Settings.",
        InvalidImageException => "That file is not an image XboxBridge can use. Try a PNG or JPG image.",
        HttpRequestException => "The image site could not be reached. Check your internet connection, then try again.",
        OperationCanceledException or TimeoutException => "The image site took too long to answer. Try again in a moment.",
        IOException or UnauthorizedAccessException =>
            "A file could not be read or saved. Check that the disk has free space and that no other program is using the file, then try again.",
        Win32Exception => "Windows could not start the program. Check that you chose the right file.",
        _ => Unknown,
    };

    private static string Describe(LibraryProblem problem) => problem switch
    {
        LibraryProblem.UnsupportedFormat =>
            "The Xbox app's library is in a format XboxBridge does not know, so nothing was changed. Install the newest version of XboxBridge.",
        LibraryProblem.Damaged =>
            "The Xbox app's library file is damaged. To get your games back, restore a backup in Settings, under Backups.",
        LibraryProblem.Lost =>
            "The Xbox app's library is empty, but your newest backup has games in it. You can restore the backup in Settings, or start a new library.",
        LibraryProblem.AddedGamesDisabled =>
            "Added games are switched off in the Xbox app. Switch them on in the Xbox app's settings, then try again.",
        LibraryProblem.XboxAppMissing =>
            "The Xbox app was not found. Install it from the Microsoft Store and open it once, then try again.",
        LibraryProblem.XboxAppWouldNotClose =>
            "The Xbox app would not close. Close it yourself, check the list below, then try again.",
        LibraryProblem.ChangesLost =>
            "The Xbox app overwrote the change. If you're in Xbox mode, try again from the desktop.",
        LibraryProblem.CannotRead =>
            "The Xbox app's library could not be read. Close the Xbox app, then try again.",
        LibraryProblem.CannotWrite =>
            "The Xbox app's library could not be saved. Check that the disk has free space, then try again.",
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
    };
}
