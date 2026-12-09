using System.Runtime.InteropServices;
using Microsoft.Win32;
using static Duskmark.Audio.CoreAudioInterop;
using static Duskmark.Audio.DeviceStream;

namespace Duskmark.Audio;

internal enum AudioSource { Off, Speakers, Microphone }

/// <summary>
/// Speakers: captures the default output (loopback).
/// Microphone: listens to every active microphone and feeds the spectrum from the one that is hearing sound,
/// switching automatically when another one becomes clearly louder.
/// </summary>
internal sealed class AudioCapture : IDisposable
{
    private const int StaleAfterMs = 250;
    private const int ScanIntervalMs = 3000;
    // About -60 dB: above room hiss, below quiet speech.
    private const double SoundLevel = 0.001;
    private const double SwitchRatio = 2.0;
    private const int MinHoldMs = 1000;

    private readonly object _gate = new();
    private readonly List<DeviceStream> _streams = [];
    private DeviceStream? _current;
    private long _lastSwitchTick;
    private Thread? _scanner;
    private volatile bool _running;

    public int SampleRate
    {
        get
        {
            lock (_gate)
            {
                return _current?.SampleRate ?? 48000;
            }
        }
    }

    public void Start(AudioSource source)
    {
        Stop();
        if (source == AudioSource.Off)
        {
            return;
        }
        _running = true;
        if (source == AudioSource.Speakers)
        {
            var stream = new DeviceStream(ERender, deviceId: null);
            stream.Start();
            lock (_gate)
            {
                _streams.Add(stream);
                _current = stream;
            }
            return;
        }
        _scanner = new Thread(ScanLoop) { IsBackground = true, Name = "Duskmark microphone scan" };
        _scanner.SetApartmentState(ApartmentState.MTA);
        _scanner.Start();
    }

    public void Stop()
    {
        _running = false;
        _scanner?.Join(1000);
        _scanner = null;
        List<DeviceStream> stopping;
        lock (_gate)
        {
            stopping = [.. _streams];
            _streams.Clear();
            _current = null;
        }
        foreach (var stream in stopping)
        {
            stream.Dispose();
        }
    }

    /// <summary>Copies the newest samples (oldest first). Returns false when no audio arrived recently.</summary>
    public bool TryGetLatest(float[] destination)
    {
        lock (_gate)
        {
            SelectSource();
            if (_current is null || !_current.IsFresh(StaleAfterMs))
            {
                return false;
            }
            _current.CopyLatest(destination);
            return true;
        }
    }

    /// <summary>Keeps the current microphone unless another is clearly louder for a while.</summary>
    private void SelectSource()
    {
        DeviceStream? loudest = null;
        foreach (var stream in _streams)
        {
            if (stream.IsFresh(StaleAfterMs) && (loudest is null || stream.Level > loudest.Level))
            {
                loudest = stream;
            }
        }
        if (loudest is null || loudest == _current)
        {
            return;
        }
        long now = Environment.TickCount64;
        bool currentGone = _current is null || !_current.IsFresh(StaleAfterMs) || !_streams.Contains(_current);
        bool clearlyLouder = loudest.Level > SoundLevel && loudest.Level > _current!.Level * SwitchRatio
            && now - _lastSwitchTick >= MinHoldMs;
        if (currentGone || clearlyLouder)
        {
            _current = loudest;
            _lastSwitchTick = now;
        }
    }

    private void ScanLoop()
    {
        while (_running)
        {
            try
            {
                Rescan();
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                // Device list unavailable right now; try again on the next scan.
            }
            for (int i = 0; i < ScanIntervalMs / 100 && _running; i++)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>Starts streams for newly connected microphones and stops those that were removed.</summary>
    private void Rescan()
    {
        var wanted = ActiveMicrophoneIds();
        var removed = new List<DeviceStream>();
        lock (_gate)
        {
            foreach (var stream in _streams.Where(s => !wanted.Contains(s.DeviceId!)).ToList())
            {
                _streams.Remove(stream);
                removed.Add(stream);
                if (_current == stream)
                {
                    _current = null;
                }
            }
            foreach (string id in wanted.Where(id => _streams.All(s => s.DeviceId != id)))
            {
                if (!_running)
                {
                    break;
                }
                var stream = new DeviceStream(ECapture, id);
                stream.Start();
                _streams.Add(stream);
            }
        }
        foreach (var stream in removed)
        {
            stream.Dispose();
        }
    }

    /// <summary>
    /// All active microphones. Bluetooth headset mics are skipped unless they are the Windows default,
    /// because opening them switches the headset to low-quality call audio.
    /// </summary>
    private static HashSet<string> ActiveMicrophoneIds()
    {
        var ids = new HashSet<string>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDeviceCollection? devices = null;
        try
        {
            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(ECapture, EConsole, out var defaultDevice) >= 0)
            {
                defaultDevice.GetId(out defaultId);
                Release(defaultDevice);
            }

            Check(enumerator.EnumAudioEndpoints(ECapture, DeviceStateActive, out devices));
            Check(devices.GetCount(out uint count));
            for (uint i = 0; i < count; i++)
            {
                if (devices.Item(i, out var device) < 0)
                {
                    continue;
                }
                if (device.GetId(out string id) >= 0 && (id == defaultId || !IsBluetooth(id)))
                {
                    ids.Add(id);
                }
                Release(device);
            }
        }
        finally
        {
            Release(devices);
            Release(enumerator);
        }
        return ids;
    }

    private static bool IsBluetooth(string endpointId)
    {
        string guid = endpointId[(endpointId.LastIndexOf('.') + 1)..];
        using var key = Registry.LocalMachine.OpenSubKey(
            $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{guid}\Properties");
        return key?.GetValueNames().Any(name => key.GetValue(name) is string value
            && value.Contains("BTH", StringComparison.OrdinalIgnoreCase)) == true;
    }

    public void Dispose() => Stop();
}
