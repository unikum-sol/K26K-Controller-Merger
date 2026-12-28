using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ControllerMerger.Core;

/// <summary>Benennt Dateien so um, dass das Ergebnis auch einen Stromausfall übersteht.</summary>
internal static partial class FileMover
{
    // Virenscanner, Datensicherung und der Explorer halten Dateien manchmal kurz offen → einige Male wiederholen.
    private const int Attempts = 10;
    private const int RetryDelayMs = 200;

    /// <summary>
    /// Kehrt erst zurück, wenn die Umbenennung auf dem Datenträger steht. Bewusst nicht File.Replace: Das überträgt die
    /// Internet-Kennzeichnung der alten Datei auf die neue, und Windows würde beim nächsten Autostart vor einer neuen EXE warnen.
    /// </summary>
    /// <exception cref="IOException">Auch nach etwa zwei Sekunden nicht möglich.</exception>
    /// <exception cref="UnauthorizedAccessException">Wie oben – so meldet Windows auch ein Ziel, das gerade geöffnet ist.</exception>
    public static void Move(string from, string to, bool replace)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (MoveFileExW(from, to, MoveWriteThrough | (replace ? MoveReplaceExisting : 0))) return;
            int error = Marshal.GetLastPInvokeError();
            if (attempt == Attempts)
            {
                string message = new Win32Exception(error).Message;
                throw error == ErrorAccessDenied ? new UnauthorizedAccessException(message) : new IOException(message);
            }
            Thread.Sleep(RetryDelayMs);
        }
    }

    private const uint MoveReplaceExisting = 1;
    private const uint MoveWriteThrough = 8;
    private const int ErrorAccessDenied = 5;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string from, string to, uint flags);
}
