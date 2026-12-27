using Microsoft.UI.Xaml.Controls;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.Settings;

public sealed partial class RestorePreviewView : UserControl
{
    public RestorePreviewView(string backup, RestorePreview preview)
    {
        Introduction = $"{backup}. All added games go back to how they were then, with their titles and covers. "
            + "The library as it is now is backed up first.";
        ComingBack = Titles(preview.ComingBack);
        Disappearing = Titles(preview.Disappearing);
        InitializeComponent();
    }

    public string Introduction { get; }

    public IReadOnlyList<string> ComingBack { get; }

    public IReadOnlyList<string> Disappearing { get; }

    private static string[] Titles(IReadOnlyList<LibraryEntry> games) => games.Count == 0
        ? ["None"]
        : games.Select(game => game.Title).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
}
