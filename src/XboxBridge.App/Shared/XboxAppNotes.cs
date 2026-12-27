namespace XboxBridge.App.Shared;

// What the user has to know around every change to the Xbox library.
public static class XboxAppNotes
{
    public const string BeforeChange = "The Xbox app will close and reopen. Finish any game you're playing first.";

    public static Notice Done(string text) => new(
        NoticeKind.Success,
        $"{text} If your Library looks empty, restart the Xbox app. Your games are safe.",
        NoticeAction.RestartXboxApp);
}
