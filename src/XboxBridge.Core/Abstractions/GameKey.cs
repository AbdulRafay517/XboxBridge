namespace XboxBridge.Core.Abstractions;

public static class GameKey
{
    // The arguments are part of it, so games that share one emulator can be told apart.
    public static string For(string executablePath, string arguments) =>
        $"{executablePath.Replace('/', '\\').ToLowerInvariant()}|{arguments}";

    // The executable is in lower case, as in the key. A path cannot hold the separator.
    public static (string ExecutablePath, string Arguments) Split(string key) =>
        key.IndexOf('|') is var cut and >= 0 ? (key[..cut], key[(cut + 1)..]) : (key, "");
}
