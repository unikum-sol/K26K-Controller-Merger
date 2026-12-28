using ControllerMerger.Core;

namespace ControllerMerger.Tests;

public class PadPreferencesTests
{
    private const string BtId = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\8&1&0&0000";
    private const string UsbId = @"HID\VID_054C&PID_0CE6&MI_03\7&2&0&0000";
    private const string XboxId = @"USB\VID_045E&PID_0B12\3039373133";

    private static readonly string Address = PadIdentity.ParseAddress("a0-b1-c2-d3-e4-f5")!;

    // Derselbe DualSense: Gerätetyp (GUID) und Geräteinstanz-ID sind über Kabel und Bluetooth verschieden.
    private static readonly PadIdentity OverBluetooth = new("050057564c050000e60c000000000000|a0-b1-c2-d3-e4-f5", Address, BtId);
    private static readonly PadIdentity OverCable = new("030057564c050000e60c000000000000|a0-b1-c2-d3-e4-f5", Address, UsbId);

    private static PadIdentity Xbox(int slot, string? id) => new($"030000005e040000120b000000007801|XInput#{slot}", null, id);

    [Theory]
    [InlineData("a0-b1-c2-d3-e4-f5", "bluetooth:A0-B1-C2-D3-E4-F5")]
    [InlineData("A0-B1-C2-D3-E4-F5", "bluetooth:A0-B1-C2-D3-E4-F5")]
    [InlineData("00-00-00-00-00-00", null)] // Platzhalter mancher Nachbauten: mehrere Controller hätten dieselbe Kennung
    [InlineData("ff-FF-ff-ff-ff-ff", null)]
    [InlineData("a0b1c2d3e4f5", null)]
    [InlineData("a0-b1-c2-d3-e4-g5", null)]
    [InlineData("a0-b1-c2-d3-e4f-5", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseAddress_OnlyAcceptsRealAddresses(string? serial, string? expected) =>
        Assert.Equal(expected, PadIdentity.ParseAddress(serial));

    [Fact]
    public void Paused_AppliesOverCableAndBluetooth()
    {
        var s = new AppSettings();
        PadPreferences.SetPaused(s, OverBluetooth, true);
        Assert.True(PadPreferences.IsPaused(s, OverCable));

        PadPreferences.SetPaused(s, OverCable, false);
        Assert.False(PadPreferences.IsPaused(s, OverBluetooth));
        Assert.Empty(s.DisabledDevices);
    }

    [Fact]
    public void Paused_XboxControllerIsRecognized_WhenWindowsGivesItAnotherSlot()
    {
        var s = new AppSettings();
        PadPreferences.SetPaused(s, Xbox(0, XboxId), true);
        Assert.True(PadPreferences.IsPaused(s, Xbox(2, XboxId)));
        Assert.False(PadPreferences.IsPaused(s, Xbox(0, @"USB\VID_045E&PID_0B12\ANOTHER")));
    }

    [Fact]
    public void Paused_BeforeTheDeviceIdIsKnown_IsLearnedLater()
    {
        var s = new AppSettings();
        PadPreferences.SetPaused(s, Xbox(1, null), true);
        Assert.True(PadPreferences.IsPaused(s, Xbox(1, XboxId)));

        Assert.True(PadPreferences.Learn(s, [Xbox(1, XboxId)]));
        Assert.Equal([XboxId], s.DisabledDevices);
        Assert.False(PadPreferences.Learn(s, [Xbox(1, XboxId)]));
    }

    [Fact]
    public void PausedEntriesFrom14_KeepWorking()
    {
        var s = AppSettings.FromJson($$"""
            { "disabledDevices": ["{{OverBluetooth.Key}}", "{{Xbox(0, null).Key}}", "03000000790000000600000000000000|\\\\?\\hid#vid_0079"] }
            """);
        Assert.Contains(Address, s.DisabledDevices);
        Assert.True(PadPreferences.IsPaused(s, OverCable)); // galt bis 1.4 nur für die Verbindung, über die pausiert wurde
        Assert.True(PadPreferences.IsPaused(s, Xbox(0, XboxId)));
        Assert.True(PadPreferences.IsPaused(s, new(@"03000000790000000600000000000000|\\?\hid#vid_0079", null, @"HID\VID_0079\1")));
    }

    [Fact]
    public void MayBePaused_OnlyWhileTheControllerIsUnknown_AndSomethingComparableIsPaused()
    {
        string[] none = [], address = [Address], slot = [Xbox(1, null).Key], device = [XboxId];
        Assert.False(Xbox(0, null).MayBeIn(none));
        Assert.False(Xbox(0, null).MayBeIn(address));
        Assert.False(Xbox(0, null).MayBeIn(slot));
        Assert.True(Xbox(0, null).MayBeIn(device));
        Assert.False(Xbox(0, XboxId).MayBeIn(device));
        Assert.False((OverCable with { DeviceId = null }).MayBeIn(device)); // die Adresse ist sofort bekannt
    }

    [Fact]
    public void Hidden_FollowsTheController_FromBluetoothToCable()
    {
        var s = new AppSettings { HiddenDevices = [XboxId] };
        PadPreferences.SetHidden(s, OverBluetooth, true);
        Assert.True(PadPreferences.IsHidden(s, OverCable));

        Assert.True(PadPreferences.Learn(s, [OverCable]));
        Assert.Equal([XboxId, BtId, UsbId], s.HiddenDevices);
        Assert.False(PadPreferences.Learn(s, [OverCable]));

        PadPreferences.SetHidden(s, OverCable, false);
        Assert.False(PadPreferences.IsHidden(s, OverBluetooth));
        Assert.Equal([XboxId], s.HiddenDevices);
        Assert.Empty(s.HiddenControllers);
    }

    [Fact]
    public void HiddenEntriesFrom14_GetTheAddressAdded()
    {
        var s = AppSettings.FromJson("""{ "hiddenDevices": [] }""");
        s.HiddenDevices.Add(BtId.ToLowerInvariant());
        Assert.False(PadPreferences.IsHidden(s, OverCable));
        Assert.True(PadPreferences.Learn(s, [OverBluetooth]));
        Assert.True(PadPreferences.IsHidden(s, OverCable));
        Assert.Single(s.HiddenDevices);
    }

    [Fact]
    public void HiddenWithoutAddress_IsTiedToTheDevice()
    {
        var s = new AppSettings();
        PadPreferences.SetHidden(s, Xbox(0, XboxId), true);
        Assert.True(PadPreferences.IsHidden(s, Xbox(3, XboxId)));
        Assert.Empty(s.HiddenControllers);
        Assert.False(PadPreferences.Learn(s, [Xbox(3, XboxId)]));

        PadPreferences.SetHidden(s, Xbox(0, null), true); // nicht zuordenbar → nichts zu verstecken
        Assert.Equal([XboxId], s.HiddenDevices);
    }

    [Fact]
    public void Hidden_DoesNotSpread_ToAnotherControllerAtTheSamePort()
    {
        // Zwei baugleiche DualSense nacheinander an derselben Buchse: Windows gibt beiden dieselbe Geräteinstanz-ID.
        var other = new PadIdentity("030057564c050000e60c000000000000|11-22-33-44-55-66", PadIdentity.ParseAddress("11-22-33-44-55-66"), UsbId);
        var s = new AppSettings();
        PadPreferences.SetHidden(s, OverCable, true);
        Assert.False(PadPreferences.IsHidden(s, other));
        Assert.False(PadPreferences.Learn(s, [other]));
        Assert.Equal([UsbId], PadPreferences.IdsToHide(s, []));
        Assert.Empty(PadPreferences.IdsToHide(s, [other])); // sonst würde HidHide den sichtbaren Controller sperren
        Assert.Equal([UsbId], PadPreferences.IdsToHide(s, [OverCable]));
        Assert.Equal([UsbId], PadPreferences.IdsToHide(s, [other with { DeviceId = null }]));

        // Beide versteckt, dann nur der eine wieder sichtbar: Der andere bleibt schon beim Einstecken versteckt.
        PadPreferences.SetHidden(s, other, true);
        Assert.True(PadPreferences.IsHidden(s, other));
        Assert.Equal([UsbId], s.HiddenDevices);
        PadPreferences.SetHidden(s, other, false);
        Assert.False(PadPreferences.IsHidden(s, other));
        Assert.True(PadPreferences.IsHidden(s, OverCable));
        Assert.Equal([UsbId], s.HiddenDevices);
    }

    [Fact]
    public void IdsToHide_ContainsControllersThatAreNotConnected()
    {
        var s = new AppSettings { HiddenDevices = [BtId, XboxId] };
        Assert.Equal([BtId, XboxId], PadPreferences.IdsToHide(s, [Xbox(0, XboxId), Xbox(1, @"USB\VID_045E&PID_0B12\ANOTHER")]));
    }

    [Fact]
    public void HiddenControllers_RoundTrip_AndSurviveGarbage()
    {
        var s = new AppSettings();
        PadPreferences.SetHidden(s, OverBluetooth, true);
        var r = AppSettings.FromJson(s.ToJson());
        Assert.True(PadPreferences.IsHidden(r, OverCable));
        Assert.Equal([BtId], r.HiddenControllers[Address.ToLowerInvariant()]);

        r = AppSettings.FromJson("""{ "hiddenControllers": { "a": null, "b": [], "c": ["", "x", "X"] }, "disabledDevices": null }""");
        Assert.Equal(["c"], r.HiddenControllers.Keys);
        Assert.Equal(["x"], r.HiddenControllers["c"]);
        Assert.Empty(AppSettings.FromJson("""{ "hiddenControllers": null }""").HiddenControllers);
    }
}
