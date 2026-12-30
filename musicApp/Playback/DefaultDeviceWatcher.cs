using System;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace musicApp.Playback;

/// <summary>
/// Reports when Windows switches the default output (headphones plugged in, a device chosen in the taskbar, a USB
/// device back after sleep). An open WASAPI stream stays on its old device, so the engine has to reopen it.
/// </summary>
public sealed class DefaultDeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _devices = new();
    private readonly SynchronizationContext _context;
    private readonly Action _changed;

    /// <param name="changed">Runs on <paramref name="context"/>.</param>
    public DefaultDeviceWatcher(SynchronizationContext context, Action changed)
    {
        _context = context;
        _changed = changed;
        _devices.RegisterEndpointNotificationCallback(this);
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        // Raised once per role; Console is the one WASAPI output opens. No id means no device is left.
        if (flow == DataFlow.Render && role == Role.Console && !string.IsNullOrEmpty(defaultDeviceId))
            _context.Post(_ => _changed(), null);
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        _devices.UnregisterEndpointNotificationCallback(this);
        _devices.Dispose();
    }
}
