using System.Runtime.InteropServices;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Media.Audio;
using global::Windows.Win32.Media.Audio.Endpoints;
using global::Windows.Win32.System.Com;

namespace Notch.Media.Windows;

/// <summary>
/// <see cref="ISystemMute"/> on top of Core Audio. Connects the first time you use it, and again after the default
/// device changes. You can't call Core Audio from inside its own callbacks, so those only mark the device as stale and
/// raise <see cref="Changed"/>. The next read, on the caller's thread, connects to the new one.
/// </summary>
public sealed class WindowsMute : ISystemMute
{
    private readonly Lock _gate = new();
    private readonly DeviceWatcher _deviceWatcher;
    private readonly VolumeWatcher _volumeWatcher;
    private IMMDeviceEnumerator? _devices;
    private IAudioEndpointVolume? _speakers;
    private volatile bool _stale = true;

    public WindowsMute()
    {
        _deviceWatcher = new DeviceWatcher(this);
        _volumeWatcher = new VolumeWatcher(this);
    }

    public event EventHandler? Changed;

    public bool? IsMuted
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return ReadLocked();
                }
                catch (COMException)
                {
                    _stale = true; // the device went away, and the new one will raise a change
                    return null;
                }
            }
        }
    }

    public void SetMuted(bool muted)
    {
        lock (_gate)
        {
            SetMutedLocked(muted);
        }
    }

    public void Disconnect()
    {
        lock (_gate)
        {
            Release();
            if (_devices is not null)
            {
                _devices.UnregisterEndpointNotificationCallback(_deviceWatcher);
                _devices = null;
            }
        }
    }

    private unsafe bool? ReadLocked()
    {
        if (Speakers() is not { } speakers)
        {
            return null;
        }

        BOOL muted;
        speakers.GetMute(&muted);
        return muted;
    }

    private unsafe void SetMutedLocked(bool muted) => Speakers()?.SetMute(muted, null);

    private unsafe IAudioEndpointVolume? Speakers()
    {
        if (!_stale)
        {
            return _speakers;
        }

        Release();
        _stale = false; // do this before connecting, so we don't lose a change that happens meanwhile
        if (_devices is null)
        {
            _devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            _devices.RegisterEndpointNotificationCallback(_deviceWatcher);
        }

        try
        {
            _devices.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);
            var id = typeof(IAudioEndpointVolume).GUID;
            device.Activate(&id, CLSCTX.CLSCTX_ALL, null, out var speakers);
            _speakers = (IAudioEndpointVolume)speakers;
            _speakers.RegisterControlChangeNotify(_volumeWatcher);
        }
        catch (COMException)
        {
            _speakers = null; // no output device
        }

        return _speakers;
    }

    private void Release()
    {
        try
        {
            _speakers?.UnregisterControlChangeNotify(_volumeWatcher);
        }
        catch (COMException)
        {
            // The device is already gone.
        }

        _speakers = null;
        _stale = true;
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class VolumeWatcher(WindowsMute owner) : IAudioEndpointVolumeCallback
    {
        public unsafe void OnNotify(AUDIO_VOLUME_NOTIFICATION_DATA* pNotify) => owner.Raise();
    }

    private sealed class DeviceWatcher(WindowsMute owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId)
        {
            if (flow == EDataFlow.eRender && role == ERole.eMultimedia)
            {
                owner._stale = true;
                owner.Raise();
            }
        }

        public void OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState)
        {
        }

        public void OnDeviceAdded(PCWSTR pwstrDeviceId)
        {
        }

        public void OnDeviceRemoved(PCWSTR pwstrDeviceId)
        {
        }

        public void OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key)
        {
        }
    }
}
