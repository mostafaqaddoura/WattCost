using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace WattCost.App.Services;

/// <summary>Shows Windows notifications.</summary>
internal sealed class Notifier : IDisposable
{
    private bool _registered;

    public event EventHandler? Clicked;

    public void Start()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        // Notifications can be blocked by policy, and from a very long folder path Windows refuses them with ArgumentException.
        // The same messages are on the Alerts page.
        catch (Exception e) when (e is COMException or ArgumentException) { Log.Error(e); }
    }

    public void Show(string title, string body)
    {
        if (!_registered) return;
        try { AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(body).BuildNotification()); }
        catch (COMException e) { Log.Error(e); }
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) => Clicked?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (!_registered) return;
        AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
        AppNotificationManager.Default.Unregister();
        _registered = false;
    }
}
