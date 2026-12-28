namespace ControllerMerger.Core;

/// <summary>
/// Die Schalter "Mitsteuern" und "Verstecken" je Controller. Reine Logik auf den Einstellungen, daher testbar.
/// <list type="bullet">
/// <item><see cref="AppSettings.DisabledDevices"/> enthält je pausiertem Controller seine beste Kennung.</item>
/// <item><see cref="AppSettings.HiddenDevices"/> enthält Geräteinstanz-IDs, weil HidHide nur diese kennt. Ein Controller mit
///       Bluetooth-Adresse hat davon mehrere (Bluetooth, je USB-Buchse); <see cref="AppSettings.HiddenControllers"/> hält
///       fest, welche zu ihm gehören.</item>
/// </list>
/// </summary>
public static class PadPreferences
{
    private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

    public static bool IsPaused(AppSettings s, PadIdentity pad) => pad.IsIn(s.DisabledDevices);

    public static void SetPaused(AppSettings s, PadIdentity pad, bool paused)
    {
        s.DisabledDevices.RemoveAll(pad.Matches);
        if (paused) s.DisabledDevices.Add(pad.Best);
    }

    public static bool IsHidden(AppSettings s, PadIdentity pad) =>
        pad.Address is { } address && s.HiddenControllers.ContainsKey(address) ||
        pad.DeviceId is { } id && s.HiddenDevices.Contains(id, Cmp) && !BelongsToOther(s, pad.Address, id);

    /// <summary>
    /// PlayStation-Controller nennen über Kabel keine Seriennummer. Windows führt deshalb zwei baugleiche, die nacheinander an
    /// derselben Buchse hängen, unter derselben Geräteinstanz-ID – die Adresse unterscheidet sie.
    /// </summary>
    private static bool BelongsToOther(AppSettings s, string? address, string id) =>
        address is not null && s.HiddenControllers.Any(c => !Cmp.Equals(c.Key, address) && c.Value.Contains(id, Cmp));

    /// <summary>
    /// Welche Geräteinstanz-IDs soll HidHide sperren? Alle versteckten, auch gerade nicht verbundene – nur nicht die, unter der
    /// im Moment ein anderer, sichtbarer Controller angeschlossen ist (siehe <see cref="BelongsToOther"/>).
    /// </summary>
    public static List<string> IdsToHide(AppSettings s, IEnumerable<PadIdentity> connected)
    {
        var visible = connected.Where(pad => !IsHidden(s, pad)).Select(pad => pad.DeviceId).ToHashSet(Cmp);
        return s.HiddenDevices.Where(id => !visible.Contains(id)).ToList();
    }

    /// <summary>Ohne Geräteinstanz-ID lässt sich nichts verstecken; der Aufruf ändert dann nichts.</summary>
    public static void SetHidden(AppSettings s, PadIdentity pad, bool hidden)
    {
        if (pad.DeviceId is not { } id) return;
        List<string> known = pad.Address is { } address && s.HiddenControllers.TryGetValue(address, out var ids) ? ids : [];
        if (hidden)
        {
            if (!s.HiddenDevices.Contains(id, Cmp)) s.HiddenDevices.Add(id);
            if (!known.Contains(id, Cmp)) known.Add(id);
            if (pad.Address is not null) s.HiddenControllers[pad.Address] = known;
        }
        else
        {
            if (pad.Address is not null) s.HiddenControllers.Remove(pad.Address);
            s.HiddenDevices.RemoveAll(entry => (Cmp.Equals(entry, id) || known.Contains(entry, Cmp)) && !BelongsToOther(s, pad.Address, entry));
        }
    }

    /// <summary>
    /// Übernimmt, was über die verbundenen Controller inzwischen bekannt ist:
    /// <list type="bullet">
    /// <item>Pausiert über den alten Schlüssel (Version 1.4 oder Klick, bevor die Geräteinstanz-ID feststand) → feste Kennung.</item>
    /// <item>Ein versteckter Controller ist jetzt anders angeschlossen → auch unter dieser Geräteinstanz-ID verstecken.</item>
    /// <item>Versteckt seit Version 1.4 → zusätzlich die Adresse merken.</item>
    /// </list>
    /// </summary>
    /// <returns>true, wenn sich die Einstellungen geändert haben.</returns>
    public static bool Learn(AppSettings s, IEnumerable<PadIdentity> pads)
    {
        bool changed = false;
        foreach (var pad in pads)
        {
            if (!Cmp.Equals(pad.Best, pad.Key) && s.DisabledDevices.Contains(pad.Key, Cmp))
            {
                SetPaused(s, pad, true);
                changed = true;
            }
            if (pad.Address is { } address && pad.DeviceId is { } id && IsHidden(s, pad) &&
                !(s.HiddenDevices.Contains(id, Cmp) &&
                  s.HiddenControllers.TryGetValue(address, out var known) && known.Contains(id, Cmp)))
            {
                SetHidden(s, pad, true);
                changed = true;
            }
        }
        return changed;
    }
}
