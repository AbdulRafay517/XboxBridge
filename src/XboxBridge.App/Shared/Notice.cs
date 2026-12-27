namespace XboxBridge.App.Shared;

public enum NoticeKind
{
    Info,
    Success,
    Warning,
    Error,
}

public enum NoticeAction
{
    None,
    OpenSettings,
    RestartXboxApp,
    UpdatePictures,
}

public sealed record Notice(NoticeKind Kind, string Text, NoticeAction Action = NoticeAction.None);

// Shows a message in the window. Null closes the one on screen, because the user has moved on to something else.
public delegate void Notify(Notice? notice);
