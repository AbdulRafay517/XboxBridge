namespace XboxBridge.Core.Abstractions;

public record ExecutableCandidate(string Path, int Score);

public record ScannedGame(
    string Folder,
    string SuggestedName,
    IReadOnlyList<ExecutableCandidate> Executables,
    bool IsAmbiguous,
    string Arguments = "");

// Skipped folders could not be read.
public record FoundGames(IReadOnlyList<ScannedGame> Games, IReadOnlyList<string> Skipped);
