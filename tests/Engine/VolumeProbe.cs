using System.Reflection;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using Reel.Playback;

// Only the two getters are used. The reserved slots preserve the COM vtable
// layout from Windows SDK mmdeviceapi.h and endpointvolume.h.
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class DeviceEnumerator { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDevices
{
    void Skip0();
    void GetDefaultAudioEndpoint(int direction, int role, out IDevice dev);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDevice
{
    void Activate(ref Guid iid, uint cls, IntPtr param, [MarshalAs(UnmanagedType.IUnknown)] out object value);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEndpoint
{
    void Skip0(); void Skip1(); void Skip2(); void Skip3(); void Skip4(); void Skip5();
    void GetMasterVolumeLevelScalar(out float value);
    void Skip7(); void Skip8(); void Skip9(); void Skip10(); void Skip11();
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool value);
}

internal sealed class VolumeProbe
{
    private readonly IEndpoint _endpoint;
    private readonly (float, bool) _baseline;

    public VolumeProbe()
    {
        var devices = (IDevices)new DeviceEnumerator();
        devices.GetDefaultAudioEndpoint(0, 1, out var dev);
        Guid iid = typeof(IEndpoint).GUID;
        dev.Activate(ref iid, 23, IntPtr.Zero, out var value);
        _endpoint = (IEndpoint)value;
        _baseline = Read();
    }

    private (float, bool) Read()
    {
        _endpoint.GetMasterVolumeLevelScalar(out float level);
        _endpoint.GetMute(out bool muted);
        return (level, muted);
    }

    public void CheckEndpoint()
    {
        if (Read() != _baseline) throw new Exception("Windows output volume or mute changed during the test.");
    }

    public void CheckPlayer(Player player)
    {
        // Check the real LibVLC values during stable playback of Silence.flac,
        // independently of the values that the controller has requested.
        var field = typeof(Player).GetField("_player", BindingFlags.Instance | BindingFlags.NonPublic);
        var native = (MediaPlayer?)field?.GetValue(player) ?? throw new Exception("No active input.");
        var state = player.Snapshot();
        if (state.Volume != native.Volume || state.Muted != native.Mute)
            throw new Exception("Native gain or mute differs from the requested value.");
        CheckEndpoint();
    }
}
