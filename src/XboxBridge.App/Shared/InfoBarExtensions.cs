using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace XboxBridge.App.Shared;

public static class InfoBarExtensions
{
    // Null hides the bar. For a bar inside a dialog, where a notice has no button.
    public static void Show(this InfoBar bar, Notice? notice)
    {
        // Narrator announces the bar when it opens, so a new message has to open it again.
        bar.IsOpen = false;
        bar.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        if (notice is null)
        {
            return;
        }

        FrameworkElementAutomationPeer.CreatePeerForElement(bar);
        bar.Severity = notice.Kind switch
        {
            NoticeKind.Error => InfoBarSeverity.Error,
            NoticeKind.Warning => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Informational,
        };
        bar.Message = notice.Text;
        bar.IsOpen = true;
    }
}
