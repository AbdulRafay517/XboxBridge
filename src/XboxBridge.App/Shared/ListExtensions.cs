using System.Collections.ObjectModel;

namespace XboxBridge.App.Shared;

public static class ListExtensions
{
    // Items already on screen stay, so a small change does not move the list.
    public static void ShowOnly<T>(this ObservableCollection<T> shown, IReadOnlyList<T> items)
    {
        foreach (T gone in shown.Except(items).ToArray())
        {
            shown.Remove(gone);
        }

        for (int index = 0; index < items.Count; index++)
        {
            int now = shown.IndexOf(items[index]);
            if (now < 0)
            {
                shown.Insert(index, items[index]);
            }
            else if (now != index)
            {
                shown.Move(now, index);
            }
        }
    }
}
