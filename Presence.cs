using System.Runtime.InteropServices;

namespace BgWatch;

/// <summary>Présence devant le PC : sert à n'envoyer au téléphone que ce qui arrive quand on est ailleurs.</summary>
internal static class Presence
{
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>Temps depuis la dernière action au clavier ou à la souris.</summary>
    public static TimeSpan IdleTime()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime));
    }

    /// <summary>« Pas au PC » : rien touché depuis 2 minutes.</summary>
    public static bool UserAway() => IdleTime() >= TimeSpan.FromMinutes(2);
}
