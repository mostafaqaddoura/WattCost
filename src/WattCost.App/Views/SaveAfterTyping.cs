using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace WattCost.App.Views;

internal static class SaveAfterTyping
{
    /// <summary>
    /// A NumberBox hands over what was typed only when it loses focus, and Windows reports that after the click that
    /// caused it. Saving at once would store the old number, so this waits until the box is done.
    /// </summary>
    public static void RunAfterInput(this DependencyObject view, ICommand command) =>
        view.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => { if (command.CanExecute(null)) command.Execute(null); });
}
