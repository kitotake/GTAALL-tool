using GtaAll.Core.Media;
using GtaAll.Presentation;
using NAudio.Wave;

namespace GtaAll.App.Services;

/// <summary>Source PCM 16 bits en mémoire pour NAudio, avec position réglable (déplacement dans le morceau).</summary>
internal sealed class PcmWaveProvider : IWaveProvider
{
    private readonly short[] _samples;
    private long _pos;   // index d'échantillon entrelacé

    public PcmWaveProvider(PcmAudio audio)
    {
        _samples = audio.Samples; Channels = audio.Channels; Rate = audio.SampleRate;
        WaveFormat = new WaveFormat(audio.SampleRate, 16, audio.Channels);
    }

    public WaveFormat WaveFormat { get; }
    public int Channels { get; }
    public int Rate { get; }
    public bool AtEnd => Interlocked.Read(ref _pos) >= _samples.Length;

    public double PositionSeconds
    {
        get => (double)(Interlocked.Read(ref _pos) / Channels) / Rate;
        set
        {
            long frame = Math.Clamp((long)(value * Rate), 0, _samples.Length / Channels);
            Interlocked.Exchange(ref _pos, frame * Channels);
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        long pos = Interlocked.Read(ref _pos);
        long left = _samples.Length - pos;
        if (left <= 0) return 0;
        int samples = (int)Math.Min(left, count / 2);
        Buffer.BlockCopy(_samples, (int)(pos * 2), buffer, offset, samples * 2);
        Interlocked.Exchange(ref _pos, pos + samples);
        return samples * 2;
    }
}

/// <summary>Sortie audio Windows (WaveOut) via NAudio.</summary>
internal sealed class NAudioOutput : IAudioOutput
{
    private WaveOutEvent? _wave;
    private PcmWaveProvider? _src;
    private float _volume = 0.8f;

    public void Load(PcmAudio audio)
    {
        _src = new PcmWaveProvider(audio);
        _wave = new WaveOutEvent { DesiredLatency = 100 };
        _wave.Init(_src);   // lève une exception s'il n'y a aucun périphérique de sortie : le lecteur l'affiche
        _wave.Volume = _volume;
    }

    public GtaAll.Presentation.PlaybackState State => _wave == null ? GtaAll.Presentation.PlaybackState.Stopped : _wave.PlaybackState switch
    {
        NAudio.Wave.PlaybackState.Playing => GtaAll.Presentation.PlaybackState.Playing,
        NAudio.Wave.PlaybackState.Paused => GtaAll.Presentation.PlaybackState.Paused,
        _ => GtaAll.Presentation.PlaybackState.Stopped
    };

    public void Play()
    {
        if (_wave == null || _src == null) return;
        if (_src.AtEnd) _src.PositionSeconds = 0;
        _wave.Play();
    }

    public void Pause() => _wave?.Pause();

    public void Stop()
    {
        if (_wave == null || _src == null) return;
        _wave.Stop();
        _src.PositionSeconds = 0;
    }

    public double Position
    {
        get => _src?.PositionSeconds ?? 0;
        set { if (_src != null) _src.PositionSeconds = value; }
    }

    public float Volume
    {
        get => _volume;
        set { _volume = Math.Clamp(value, 0f, 1f); if (_wave != null) _wave.Volume = _volume; }
    }

    public void Dispose() { _wave?.Dispose(); _wave = null; }
}

internal sealed class NAudioOutputFactory : IAudioOutputFactory
{
    public IAudioOutput Create() => new NAudioOutput();
}
