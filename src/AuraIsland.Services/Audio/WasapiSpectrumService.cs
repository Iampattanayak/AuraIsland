using AuraIsland.Core.Events;
using NAudio.Dsp;
using NAudio.Wave;

namespace AuraIsland.Services.Audio;

/// <summary>
/// Captures active system audio via WASAPI Loopback and computes a 24-band logarithmic FFT spectrum.
/// Automatically goes quiet when audio is silent so the renderer can sleep at 0fps.
/// </summary>
public sealed class WasapiSpectrumService : IDisposable
{
    public const int BandCount = 24;
    private const int FftSize = 1024; // Power of 2
    private const int FftM = 10;      // log2(1024)

    private readonly IEventBus _eventBus;
    private readonly float[] _ringBuffer = new float[FftSize];
    private readonly Complex[] _fftBuffer = new Complex[FftSize];
    private readonly float[] _hannWindow = new float[FftSize];
    private readonly float[] _smoothedBands = new float[BandCount];
    private readonly object _sync = new();
    private readonly object _captureSync = new();

    private WasapiLoopbackCapture? _capture;
    private int _ringIndex;
    private long _lastPublishTicks;
    private bool _wasActive;
    private bool _isEnabled = true;
    private bool _isFullscreenPaused;

    public WasapiSpectrumService(IEventBus eventBus)
    {
        _eventBus = eventBus;
        for (int i = 0; i < FftSize; i++)
        {
            _hannWindow[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1))));
        }
    }

    public bool IsPausedForFullscreen => _isFullscreenPaused;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            _isEnabled = value;
            if (!value)
            {
                StopCaptureAndReset();
            }
            else if (!_isFullscreenPaused)
            {
                Start();
            }
        }
    }

    public void SetFullscreenPaused(bool paused)
    {
        if (_isFullscreenPaused == paused)
        {
            return;
        }

        _isFullscreenPaused = paused;
        if (paused)
        {
            StopCaptureAndReset();
        }
        else if (_isEnabled)
        {
            Start();
        }
    }

    public void RestartCapture()
    {
        StopCaptureAndReset();
        if (_isEnabled && !_isFullscreenPaused)
        {
            Start();
        }
    }

    public void Start()
    {
        lock (_captureSync)
        {
            if (_capture is not null || !_isEnabled || _isFullscreenPaused)
            {
                return;
            }

            try
            {
                _capture = new WasapiLoopbackCapture();
                _capture.DataAvailable += OnAudioDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;
                _capture.StartRecording();
            }
            catch
            {
                _capture?.Dispose();
                _capture = null;
            }
        }
    }

    private void StopCaptureAndReset()
    {
        lock (_captureSync)
        {
            if (_capture is not null)
            {
                _capture.DataAvailable -= OnAudioDataAvailable;
                _capture.RecordingStopped -= OnRecordingStopped;
                try
                {
                    _capture.StopRecording();
                }
                catch
                {
                }
                _capture.Dispose();
                _capture = null;
            }
        }

        Array.Clear(_smoothedBands);
        if (_wasActive)
        {
            _wasActive = false;
            _eventBus.Publish(new AudioSpectrumUpdatedEvent(new float[BandCount], 0f, false, DateTimeOffset.UtcNow));
        }
    }

    private void OnAudioDataAvailable(object? sender, WaveInEventArgs e)
    {
        WasapiLoopbackCapture? cap = _capture;
        if (!_isEnabled || e.BytesRecorded == 0 || cap is null)
        {
            return;
        }

        WaveFormat fmt = cap.WaveFormat;
        int bytesPerSample = fmt.BitsPerSample / 8;
        int channels = Math.Max(1, fmt.Channels);
        int frameBytes = bytesPerSample * channels;
        if (frameBytes <= 0)
        {
            return;
        }

        lock (_sync)
        {
            for (int offset = 0; offset + frameBytes <= e.BytesRecorded; offset += frameBytes)
            {
                float monoSample = 0f;
                if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && bytesPerSample == 4)
                {
                    for (int ch = 0; ch < channels; ch++)
                    {
                        monoSample += BitConverter.ToSingle(e.Buffer, offset + ch * 4);
                    }
                    monoSample /= channels;
                }
                else if (bytesPerSample == 2)
                {
                    for (int ch = 0; ch < channels; ch++)
                    {
                        monoSample += BitConverter.ToInt16(e.Buffer, offset + ch * 2) / 32768f;
                    }
                    monoSample /= channels;
                }

                _ringBuffer[_ringIndex] = monoSample;
                _ringIndex = (_ringIndex + 1) & (FftSize - 1);
            }

            // Throttle FFT publish to ~60Hz max to stay well within <0.5% CPU budget
            long nowTicks = Environment.TickCount64;
            if (nowTicks - _lastPublishTicks < 16)
            {
                return;
            }
            _lastPublishTicks = nowTicks;

            ComputeAndPublishSpectrum(fmt.SampleRate);
        }
    }

    private void ComputeAndPublishSpectrum(int sampleRate)
    {
        for (int i = 0; i < FftSize; i++)
        {
            int idx = (_ringIndex + i) & (FftSize - 1);
            _fftBuffer[i].X = _ringBuffer[idx] * _hannWindow[i];
            _fftBuffer[i].Y = 0f;
        }

        FastFourierTransform.FFT(true, FftM, _fftBuffer);

        int halfBins = FftSize / 2;
        double minFreq = 45.0;
        double maxFreq = Math.Min(16000.0, sampleRate * 0.45);
        double logRatio = Math.Log(maxFreq / minFreq);

        float peak = 0f;
        for (int band = 0; band < BandCount; band++)
        {
            double fStart = minFreq * Math.Exp(logRatio * band / BandCount);
            double fEnd = minFreq * Math.Exp(logRatio * (band + 1) / BandCount);

            int binStart = Math.Clamp((int)(fStart * FftSize / sampleRate), 1, halfBins - 1);
            int binEnd = Math.Clamp((int)Math.Ceiling(fEnd * FftSize / sampleRate), binStart, halfBins - 1);

            double sum = 0.0;
            int count = 0;
            for (int bin = binStart; bin <= binEnd; bin++)
            {
                float re = _fftBuffer[bin].X;
                float im = _fftBuffer[bin].Y;
                sum += Math.Sqrt(re * re + im * im);
                count++;
            }

            float avgMag = count > 0 ? (float)(sum / count) : 0f;
            // Convert magnitude to perceptual dB-like 0..1 curve
            float normalized = Math.Clamp((float)(Math.Log10(1.0 + avgMag * 90.0) / 1.35), 0f, 1f);

            float prev = _smoothedBands[band];
            float smoothed = normalized > prev
                ? prev * 0.35f + normalized * 0.65f
                : prev * 0.80f + normalized * 0.20f;

            if (smoothed < 0.01f)
            {
                smoothed = 0f;
            }

            _smoothedBands[band] = smoothed;
            if (smoothed > peak)
            {
                peak = smoothed;
            }
        }

        bool isActive = peak > 0.01f;
        if (!isActive && !_wasActive)
        {
            return;
        }

        _wasActive = isActive;
        float[] copy = new float[BandCount];
        Array.Copy(_smoothedBands, copy, BandCount);
        _eventBus.Publish(new AudioSpectrumUpdatedEvent(copy, peak, isActive, DateTimeOffset.UtcNow));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        // Device changed or disconnected; keep silent without crashing
    }

    public void Dispose()
    {
        StopCaptureAndReset();
    }
}
