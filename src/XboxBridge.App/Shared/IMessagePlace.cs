using Microsoft.UI.Xaml.Controls;

namespace XboxBridge.App.Shared;

// A page that scrolls gives the window's message a place inside what scrolls, so it cannot crowd out the content.
public interface IMessagePlace
{
    Panel MessagePlace { get; }
}
