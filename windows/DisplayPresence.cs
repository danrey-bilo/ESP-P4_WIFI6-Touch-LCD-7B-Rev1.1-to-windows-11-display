using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace P4Display;

// The tray owns this event for the lifetime of a verified USB session.
// Windows closes it on process exit. The service never receives a command,
// a device instance ID, or a file path from the interactive user.
internal sealed class DisplayPresence : IDisposable
{
    readonly EventWaitHandle connected;

    static string EventName(UsbPort port)
    {
        string id = port.Bridge != null ? $"UART:{port.Bridge}" : $"USB:{port.Mac}";
        var key = Encoding.UTF8.GetBytes($"{port.Name}:{id}".ToUpperInvariant());
        return @"Global\P4Display7B-Online-" + Convert.ToHexString(SHA256.HashData(key));
    }

    internal DisplayPresence(UsbPort port)
    {
        using var owner = WindowsIdentity.GetCurrent();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var acl = new EventWaitHandleSecurity();
        acl.AddAccessRule(new EventWaitHandleAccessRule(owner.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new EventWaitHandleAccessRule(system, EventWaitHandleRights.Synchronize, AccessControlType.Allow));
        connected = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, EventName(port), out _, acl);
        connected.Set();
    }

    static bool IsStreaming(UsbPort port)
    {
        try
        {
            if (!EventWaitHandleAcl.TryOpenExisting(EventName(port), EventWaitHandleRights.Synchronize, out var active)) return false;
            using (active) return active.WaitOne(0);
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }

    // An approved UAC restart briefly transfers the USB session between two
    // tray processes. Never retain the output once the physical port is gone.
    internal sealed class Tracker
    {
        UsbPort? active;
        long lastSeen;

        internal bool Requested(UsbPort[] ports, long now)
        {
            if (Array.Find(ports, IsStreaming) is { } current)
            {
                active = current;
                lastSeen = now;
                return true;
            }
            if (active != null && ports.Contains(active) && now - lastSeen < 1500) return true;
            active = null;
            return false;
        }
    }

    internal static DisplayPresence Open(UsbPort port, Link link, CancellationToken cancel)
    {
        var presence = new DisplayPresence(port);
        try
        {
            // Starting the IDD can outlast the firmware's three-second timeout.
            // Keep the link alive while Windows enumerates the new monitor.
            if (AdapterService.IsInstalled)
            {
                for (int attempt = 0; !Displays.Available(); attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (attempt >= 40)
                        throw new IOException("P4 adapter did not start. Check the P4 Display Monitor service.");
                    if (attempt % 4 == 0) link.Send(Wire.Ping);
                    cancel.WaitHandle.WaitOne(200);
                }
            }
            return presence;
        }
        catch
        {
            presence.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        connected.Reset();
        connected.Dispose();
    }
}
