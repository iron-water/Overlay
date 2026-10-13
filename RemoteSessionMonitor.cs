using System.Runtime.InteropServices;

namespace DesktopOverlay.Native;

internal static class RemoteSessionMonitor
{
    private const int SmRemoteSession = 0x1000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public static bool IsRemoteSessionActive()
    {
        if (GetSystemMetrics(SmRemoteSession) != 0)
        {
            return true;
        }

        var sessionName = Environment.GetEnvironmentVariable("SESSIONNAME") ?? string.Empty;
        return sessionName.StartsWith("RDP-", StringComparison.OrdinalIgnoreCase);
    }
}
