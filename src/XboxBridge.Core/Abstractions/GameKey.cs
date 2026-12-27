namespace XboxBridge.Core.Abstractions;

public static class GameKey
{
    // The arguments are part of it, so games that share one emulator can be told apart.
    public static string For(string executablePath, string arguments) =>
        $"{executablePath.Replace('/', '\\').ToLowerInvariant()}|{arguments}";
}
