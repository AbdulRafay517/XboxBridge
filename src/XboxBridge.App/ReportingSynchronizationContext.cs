using Microsoft.UI.Dispatching;

namespace XboxBridge.App;

// WinUI's own context lets an exception from an async event handler end the app without raising UnhandledException:
// https://github.com/microsoft/microsoft-ui-xaml/issues/10447
internal sealed class ReportingSynchronizationContext(DispatcherQueue queue, Action<Exception> report)
    : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => queue.TryEnqueue(() =>
    {
        try
        {
            d(state);
        }
        catch (Exception e)
        {
            report(e);
        }
    });

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => new ReportingSynchronizationContext(queue, report);
}
