using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Pepite
{
    /// <summary>
    /// Captures what the PC is playing (WASAPI loopback) and turns it into 128 values in 0..1:
    /// 64 log-spaced frequency bands for the left channel, then 64 for the right
    /// (the layout web wallpapers expect from wallpaperRegisterAudioListener).
    /// Only runs while a wallpaper asked for it.
    /// </summary>
    internal sealed class AudioEngine : IDisposable
    {
        private const int N = 1024;        // FFT size
        private const int Bands = 64;

        private WasapiLoopbackCapture _capture;
        private readonly float[] _left = new float[N], _right = new float[N];
        private int _pos, _fresh;
        private readonly float[] _bands = new float[Bands * 2];
        private readonly object _lock = new object();
        private int[] _edges;               // FFT bin where each band starts (Bands + 1 entries)
        private DateTime _lastData;

        public bool Running => _capture != null;

        public void Start()
        {
            if (_capture != null) return;
            try
            {
                _capture = new WasapiLoopbackCapture();
                BuildEdges(_capture.WaveFormat.SampleRate);
                _capture.DataAvailable += OnData;
                _capture.RecordingStopped += (s, e) => { };
                _capture.StartRecording();
            }
            catch (Exception ex)
            {
                DesktopHost.Log("audio: " + ex.Message);
                _capture?.Dispose();
                _capture = null;
            }
        }

        public void Stop()
        {
            if (_capture == null) return;
            try { _capture.StopRecording(); } catch { }
            _capture.Dispose();
            _capture = null;
            lock (_lock) Array.Clear(_bands, 0, _bands.Length);
        }

        public void Dispose() => Stop();

        /// <summary>Current spectrum. Fades out when nothing has been playing for a moment.</summary>
        public float[] Snapshot()
        {
            lock (_lock)
            {
                if ((DateTime.UtcNow - _lastData).TotalMilliseconds > 150)
                    for (int i = 0; i < _bands.Length; i++) _bands[i] *= 0.8f;
                return (float[])_bands.Clone();
            }
        }

        private void BuildEdges(int sampleRate)
        {
            // 64 bands spread logarithmically from 30 Hz to 16 kHz.
            _edges = new int[Bands + 1];
            double fMin = 30, fMax = Math.Min(16000, sampleRate / 2.0 - 1);
            for (int i = 0; i <= Bands; i++)
            {
                double f = fMin * Math.Pow(fMax / fMin, i / (double)Bands);
                _edges[i] = Math.Clamp((int)Math.Round(f * N / sampleRate), 1, N / 2 - 1);
            }
            for (int i = 1; i <= Bands; i++)
                if (_edges[i] <= _edges[i - 1]) _edges[i] = Math.Min(N / 2 - 1, _edges[i - 1] + 1);
        }

        private void OnData(object sender, WaveInEventArgs e)
        {
            var fmt = _capture?.WaveFormat;
            if (fmt == null || e.BytesRecorded == 0) return;
            int ch = fmt.Channels;
            bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                           (fmt.Encoding == WaveFormatEncoding.Extensible && fmt.BitsPerSample == 32);
            int bytes = fmt.BitsPerSample / 8;
            int frames = e.BytesRecorded / (bytes * ch);

            for (int i = 0; i < frames; i++)
            {
                int o = i * bytes * ch;
                float l = Sample(e.Buffer, o, isFloat, bytes);
                float r = ch > 1 ? Sample(e.Buffer, o + bytes, isFloat, bytes) : l;
                _left[_pos] = l;
                _right[_pos] = r;
                _pos = (_pos + 1) % N;
                if (++_fresh >= N / 2) { _fresh = 0; Analyse(); }
            }
        }

        private static float Sample(byte[] b, int o, bool isFloat, int bytes)
        {
            if (isFloat) return BitConverter.ToSingle(b, o);
            if (bytes == 2) return BitConverter.ToInt16(b, o) / 32768f;
            if (bytes == 3) return ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f;
            return BitConverter.ToInt32(b, o) / 2147483648f;
        }

        private void Analyse()
        {
            var l = Spectrum(_left);
            var r = Spectrum(_right);
            lock (_lock)
            {
                Fill(l, 0);
                Fill(r, Bands);
                _lastData = DateTime.UtcNow;
            }
        }

        private void Fill(double[] mags, int offset)
        {
            for (int b = 0; b < Bands; b++)
            {
                double sum = 0;
                int from = _edges[b], to = Math.Max(_edges[b] + 1, _edges[b + 1]);
                for (int k = from; k < to; k++) sum = Math.Max(sum, mags[k]);
                // Amplitude -> dB -> 0..1 over a 60 dB range.
                double db = 20 * Math.Log10(sum + 1e-9);
                float v = (float)Math.Clamp((db + 60) / 60, 0, 1);
                float old = _bands[offset + b];
                _bands[offset + b] = v > old ? v : old * 0.85f + v * 0.15f; // fast attack, smooth release
            }
        }

        /// <summary>Hann-windowed FFT of the ring buffer; returns amplitudes for bins 0..N/2.</summary>
        private double[] Spectrum(float[] ring)
        {
            var re = new double[N];
            var im = new double[N];
            for (int i = 0; i < N; i++)
            {
                double w = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (N - 1)));
                re[i] = ring[(_pos + i) % N] * w;
            }
            Fft(re, im);
            var mags = new double[N / 2 + 1];
            for (int k = 0; k <= N / 2; k++)
                mags[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) / (N / 4.0); // ~ sine amplitude
            return mags;
        }

        private static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    double cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = i + k + len / 2;
                        double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                        double ncr = cr * wr - ci * wi;
                        ci = cr * wi + ci * wr; cr = ncr;
                    }
                }
            }
        }
    }
}
