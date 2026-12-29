// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace BluettiWidget;

/// <summary>Windows notifications. They stay in the notification centre until read.</summary>
static class Toast
{
    const string Id = "BluettiWidget";
    static readonly List<ToastNotification> Alive = []; // a collected notification loses its click

    public static void Show(string title, string text, Action clicked)
    {
        try
        {
            // A program without an installer has to introduce itself to Windows this way.
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + Id)) key.SetValue("DisplayName", "Bluetti Widget");
            var xml = new XmlDocument();
            xml.LoadXml($"<toast><visual><binding template='ToastGeneric'><text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(text)}</text></binding></visual></toast>");
            var toast = new ToastNotification(xml);
            toast.Activated += (_, _) => clicked();
            toast.Failed += (_, e) => Log.Write("notification: " + e.ErrorCode.Message);
            Alive.Add(toast);
            if (Alive.Count > 20) Alive.RemoveAt(0);
            ToastNotificationManager.CreateToastNotifier(Id).Show(toast);
        }
        catch (Exception e) { Log.Write("notification: " + e.Message); }
    }
}
