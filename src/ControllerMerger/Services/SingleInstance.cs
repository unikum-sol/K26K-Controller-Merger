using System.Security.AccessControl;
using System.Security.Principal;
using ControllerMerger.Interop;

namespace ControllerMerger.Services;

/// <summary>
/// Die App läuft je Windows-Sitzung nur einmal. Ein zweiter Start bittet die laufende Instanz, ihr Fenster zu öffnen.
/// Die Namen gehören zur Vereinbarung zwischen den Versionen und dürfen sich nicht ändern.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\K26KControllerMerger.Instance";
    private const string ShowEventName = @"Local\K26KControllerMerger.ShowSettings";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly RegisteredWaitHandle _showWait;

    private SingleInstance(Mutex mutex, Action show)
    {
        _mutex = mutex;
        // Auch hier nur der eigene Benutzer, siehe TryAcquire.
        var rights = new EventWaitHandleSecurity();
        rights.AddAccessRule(new EventWaitHandleAccessRule(CurrentUser, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        _show = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, ShowEventName, out _, rights);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, -1, false);
    }

    private static SecurityIdentifier CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!;
        }
    }

    /// <param name="show">Ein zweiter Start möchte das Fenster sehen (kommt auf einem Hintergrund-Thread).</param>
    /// <returns>null, wenn die App schon läuft.</returns>
    /// <exception cref="UnauthorizedAccessException">
    /// Die App läuft schon, aber mit anderen Rechten (als Administrator oder unter einem anderen Benutzer).
    /// </exception>
    public static SingleInstance? TryAcquire(Action show)
    {
        // Ohne ausdrückliche Freigabe dürfte ein normaler zweiter Start die Sperre einer Instanz, die als Administrator
        // läuft, nicht einmal öffnen.
        var rights = new MutexSecurity();
        rights.AddAccessRule(new MutexAccessRule(CurrentUser, MutexRights.FullControl, AccessControlType.Allow));
        var mutex = MutexAcl.Create(true, MutexName, out bool isFirst, rights);
        if (isFirst) return new SingleInstance(mutex, show);
        mutex.Dispose();
        return null;
    }

    /// <summary>Bittet die laufende Instanz, ihre Einstellungen zu öffnen.</summary>
    public static void ShowRunning()
    {
        try
        {
            using var show = EventWaitHandle.OpenExisting(ShowEventName);
            // Nur der gerade gestartete Prozess darf Fenster nach vorn holen; er gibt dieses Recht weiter.
            Native.AllowSetForegroundWindow(Native.AnyProcess);
            show.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException) { }
    }

    public void Dispose()
    {
        _showWait.Unregister(null);
        _show.Dispose();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }
}
