using XboxBridge.Core.XboxLibrary;
using static XboxBridge.Core.Games.GameLinks;

namespace XboxBridge.Core.Games;

internal static class LibraryChanges
{
    public static LibraryEntry EntryFor(Guid id, GameDraft draft, string image) =>
        new(id, draft.Title, draft.ExecutablePath, draft.Arguments, image);

    // Returns the games the library turned out to have already. May run twice and see its own earlier result.
    public static HashSet<Guid> AddMissing(LibraryDocument document, IReadOnlyList<LibraryEntry> games, DateTimeOffset now)
    {
        IReadOnlyList<LibraryEntry> entries = document.Entries;
        HashSet<Guid> ids = entries.Select(entry => entry.Id).ToHashSet();
        HashSet<string> keys = entries.Select(KeyOf).ToHashSet();
        HashSet<Guid> duplicates = [];
        foreach (LibraryEntry entry in games.Where(entry => !ids.Contains(entry.Id)))
        {
            if (keys.Add(KeyOf(entry)))
            {
                document.Add(entry, now);
            }
            else
            {
                duplicates.Add(entry.Id);
            }
        }

        return duplicates;
    }

    public static LibraryEntry FindEditable(IReadOnlyList<LibraryEntry> entries, Guid id, GameDraft draft)
    {
        LibraryEntry current = entries.FirstOrDefault(entry => entry.Id == id)
            ?? throw new InvalidOperationException("The game is no longer in the Xbox library.");
        if (KeyOf(current) == KeyOf(draft))
        {
            return current; // an existing duplicate must stay editable
        }

        return entries.FirstOrDefault(entry => KeyOf(entry) == KeyOf(draft)) is { } other
            ? throw new DuplicateGameException(other.Title)
            : current;
    }
}
