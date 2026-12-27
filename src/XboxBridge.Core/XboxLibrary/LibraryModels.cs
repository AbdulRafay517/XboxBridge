namespace XboxBridge.Core.XboxLibrary;

public sealed record LibraryEntry(Guid Id, string Title, string ExecutablePath, string Arguments, string ImagePath);

public enum LibraryProblem
{
    UnsupportedFormat,

    // Not even JSON, as after an interrupted save.
    Damaged,

    // Blank or missing, although the newest backup holds games.
    Lost,
    AddedGamesDisabled,
    XboxAppMissing,
    XboxAppWouldNotClose,
    ChangesLost,
    CannotRead,
    CannotWrite,
}

public sealed class LibraryException(LibraryProblem problem, Exception? inner = null)
    : Exception($"Xbox library: {problem}", inner)
{
    public LibraryProblem Problem { get; } = problem;
}
