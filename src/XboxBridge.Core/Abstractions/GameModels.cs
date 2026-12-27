namespace XboxBridge.Core.Abstractions;

public record ExecutableCandidate(string Path, int Score);

public record ScannedGame(
    string Folder,
    string SuggestedName,
    IReadOnlyList<ExecutableCandidate> Executables,
    bool IsAmbiguous,
    string Arguments = "");
