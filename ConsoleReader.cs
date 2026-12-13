namespace BgWatch;

/// <summary>Texte visible d'une console : quelques lignes autour du curseur + le haut de la fenêtre.</summary>
public sealed record ConsoleTail(string[] Lines, int CursorIndex, string[] TopLines)
{
    public string CursorLine => CursorIndex >= 0 && CursorIndex < Lines.Length ? Lines[CursorIndex] : "";
}

/// <summary>
/// S'attache brièvement à la console d'un autre processus (AttachConsole) pour lire son écran.
/// Une seule console à la fois par processus : tous les appels passent par le thread du scanner.
/// </summary>
internal static class ConsoleReader
{
    static readonly object Gate = new();
    static bool _handlerInstalled;
    // Gardé en vie : sans ça, un Ctrl+C dans la console observée tuerait BgWatch.
    static readonly Native.ConsoleCtrlHandler Handler = _ => true;

    public static ConsoleTail? Read(uint pid, int linesAbove = 30, int topLines = 6)
    {
        lock (Gate)
        {
            Native.FreeConsole();
            if (!Native.AttachConsole(pid)) return null;
            try
            {
                if (!_handlerInstalled) _handlerInstalled = Native.SetConsoleCtrlHandler(Handler, true);

                IntPtr h = Native.CreateFileW("CONOUT$", Native.GENERIC_READ | Native.GENERIC_WRITE,
                    Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h == Native.INVALID_HANDLE_VALUE || h == IntPtr.Zero) return null;
                try
                {
                    if (!Native.GetConsoleScreenBufferInfo(h, out var info)) return null;
                    int width = Math.Max(1, (int)info.dwSize.X);
                    int cursorY = info.dwCursorPosition.Y;
                    int bottom = Math.Min(Math.Max(cursorY, (int)info.srWindow.Bottom), cursorY + 2);
                    bottom = Math.Min(bottom, info.dwSize.Y - 1);
                    int top = Math.Max(Math.Max(0, (int)info.srWindow.Top), cursorY - linesAbove);
                    top = Math.Min(top, cursorY);

                    var buf = new char[width];
                    string ReadLine(int y)
                    {
                        Native.ReadConsoleOutputCharacterW(h, buf, (uint)width, new Native.COORD { X = 0, Y = (short)y }, out uint n);
                        return new string(buf, 0, (int)Math.Min(n, (uint)width)).TrimEnd();
                    }

                    var lines = new string[bottom - top + 1];
                    for (int y = top; y <= bottom; y++) lines[y - top] = ReadLine(y);

                    int winTop = info.srWindow.Top;
                    int topEnd = Math.Min(winTop + topLines, info.dwSize.Y);
                    var tops = new List<string>();
                    for (int y = winTop; y < topEnd; y++)
                        if (y < top || y > bottom) tops.Add(ReadLine(y));

                    return new ConsoleTail(lines, cursorY - top, tops.ToArray());
                }
                finally { Native.CloseHandle(h); }
            }
            catch { return null; }
            finally { Native.FreeConsole(); }
        }
    }
}
