using System.Globalization;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.Settings;

// Without a number of games, the backup could not be read.
public sealed record BackupRow(LibraryBackup Backup, string Name, int? Games)
{
    public bool CanRestore => Games is not null;

    public string Detail => Games switch
    {
        null => "This backup can't be read",
        1 => "1 game",
        int count => $"{count} games",
    };

    // With seconds, because two changes often come within the same minute.
    public static string NameFor(DateTimeOffset takenAt, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        DateTime taken = TimeZoneInfo.ConvertTime(takenAt, zone).DateTime;
        string day = (TimeZoneInfo.ConvertTime(now, zone).Date - taken.Date).Days switch
        {
            0 => "Today",
            1 => "Yesterday",
            _ => taken.ToString("D", culture),
        };
        return $"{day}, {taken.ToString("T", culture)}";
    }
}
