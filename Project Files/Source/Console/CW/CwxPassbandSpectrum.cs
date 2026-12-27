//=================================================================
// CwxPassbandSpectrum.cs
// Spectrum of the Thetis receiver audio, cropped to the RX filter width.
// Column timing matches cw-skimmer's wide Spectrum path: 1024-point Hann
// FFT, hop = FFT length, so the decoder's column period is 1/binWidth.
// New columns are the newest (right-hand) edge of the waterfall.
//=================================================================

using System;
using System.Collections.Generic;

namespace Thetis
{
	public sealed class CwxSpectrumColumn
	{
		public float[] Power;
		public int FirstBin;
		public float BinHz;
		public float LowHz;
		public float HighHz;
		public float NoiseDb;
		public float DecodeDb;
		public float TimingBinWidth;
		public float PeakHz;
	}

	/// <summary>
	/// Builds Spectrum waterfall columns from a copy of filtered receiver audio.
	/// The displayed span is the RX filter width (lowHz..highHz).
	/// </summary>
	public sealed class CwxPassbandSpectrum
	{
		public const int FftN = 1024;

		private readonly float[] _window = new float[FftN];
		private readonly float[] _re = new float[FftN];
		private readonly float[] _im = new float[FftN];
		private readonly float[] _power = new float[FftN / 2];
		private readonly float[] _ring = new float[FftN * 8];
		private readonly List<CwxSpectrumColumn> _history = new List<CwxSpectrumColumn>();
		private readonly List<CwxSpectrumColumn> _pending = new List<CwxSpectrumColumn>();
		private readonly List<float> _noiseSort = new List<float>();

		private int _stored;
		private int _ringW;
		private long _absWrite;
		private long _absFft;
		private int _rate;
		private int _lowHz = 100;
		private int _highHz = 1100;
		private int _decodeHz = 600;
		private int _generation;

		public CwxPassbandSpectrum()
		{
			for (int i = 0; i < FftN; i++)
			{
				double x = 2.0 * Math.PI * i / (FftN - 1);
				_window[i] = (float)(0.5 * (1.0 - Math.Cos(x)));
			}
			ResetFft();
		}

		public int Generation
		{
			get { return _generation; }
		}

		public int LowHz
		{
			get { return _lowHz; }
		}

		public int HighHz
		{
			get { return _highHz; }
		}

		public int DecodeHz
		{
			get { return _decodeHz; }
		}

		public int HistoryCount
		{
			get { return _history.Count; }
		}

		public CwxSpectrumColumn History(int index)
		{
			return _history[index];
		}

		public void SetPassband(int lowHz, int highHz, int decodeHz)
		{
			if (lowHz > highHz)
			{
				int swap = lowHz;
				lowHz = highHz;
				highHz = swap;
			}
			if (highHz - lowHz < 1)
				highHz = lowHz + 1;
			if (decodeHz < lowHz)
				decodeHz = lowHz;
			if (decodeHz > highHz)
				decodeHz = highHz;
			if (lowHz == _lowHz && highHz == _highHz && decodeHz == _decodeHz)
				return;
			bool edges = lowHz != _lowHz || highHz != _highHz;
			_lowHz = lowHz;
			_highHz = highHz;
			_decodeHz = decodeHz;
			if (edges)
			{
				_history.Clear();
				_pending.Clear();
				_generation++;
			}
		}

		/// <summary>
		/// Audio frequencies occupied by the RX filter. Lower sideband is mirrored
		/// into positive audio. CW copy is taken at the pitch when it sits in the passband.
		/// </summary>
		public static void MapPassband(int filterLow, int filterHigh, int cwPitch, bool lowerSideband, bool cw,
			out int lowHz, out int highHz, out int decodeHz)
		{
			int lo = filterLow;
			int hi = filterHigh;
			if (lo > hi)
			{
				int swap = lo;
				lo = hi;
				hi = swap;
			}
			if (lowerSideband)
			{
				int mirroredLow = -hi;
				int mirroredHigh = -lo;
				lo = mirroredLow;
				hi = mirroredHigh;
				if (lo > hi)
				{
					int swap = lo;
					lo = hi;
					hi = swap;
				}
			}
			if (hi - lo < 1)
				hi = lo + 1;
			int target = cw ? cwPitch : (lo + hi) / 2;
			if (target < lo)
				target = lo;
			if (target > hi)
				target = hi;
			lowHz = lo;
			highHz = hi;
			decodeHz = target;
		}

		/// <summary>
		/// Newest column index is drawn at the right edge. Older columns sit to its left.
		/// </summary>
		public static int ColumnX(int index, int count, int width)
		{
			if (width <= 0 || count <= 0 || index < 0 || index >= count)
				return -1;
			int x = width - (count - index);
			if (x < 0 || x >= width)
				return -1;
			return x;
		}

		/// <summary>
		/// Grayscale map from SpectrumWidget::powerToColor. Floor+8 dB is black,
		/// and the next 35 dB rises to white.
		/// </summary>
		public static int PowerToGray(float powerDb, float noiseFloorDb)
		{
			if (float.IsNaN(powerDb) || float.IsInfinity(powerDb))
				return 0;
			float floor = Math.Max(-110.0f, noiseFloorDb);
			float threshold = floor + 8.0f;
			if (powerDb < threshold)
				return 0;
			float t = (powerDb - threshold) / 35.0f;
			if (t < 0.0f) t = 0.0f;
			if (t > 1.0f) t = 1.0f;
			t = (float)Math.Pow(t, 0.85);
			int v = (int)(t * 255.0f + 0.5f);
			if (v < 0) v = 0;
			if (v > 255) v = 255;
			return (v << 16) | (v << 8) | v;
		}

		public void ResetAudio()
		{
			ResetFft();
			_history.Clear();
			_pending.Clear();
			_generation++;
		}

		public void TakePending(List<CwxSpectrumColumn> into)
		{
			into.Clear();
			for (int i = 0; i < _pending.Count; i++)
				into.Add(_pending[i]);
			_pending.Clear();
		}

		public void AppendSamples(float[] src, int count, int rate)
		{
			if (src == null || count <= 0 || rate <= 0)
				return;
			if (rate != _rate)
			{
				_rate = rate;
				ResetFft();
				_history.Clear();
				_pending.Clear();
				_generation++;
			}
			int n = _ring.Length;
			int offset = 0;
			while (offset < count)
			{
				/* Produce before the ring overwrites a window that has not been FFT'd. */
				int pending = (int)(_absWrite - _absFft);
				if (pending < 0)
					pending = 0;
				int room = n - pending;
				if (room < 1)
					room = 1;
				int take = count - offset;
				if (take > room)
					take = room;
				for (int i = 0; i < take; i++)
				{
					_ring[_ringW] = src[offset + i];
					_ringW++;
					if (_ringW >= n)
						_ringW = 0;
				}
				offset += take;
				_absWrite += take;
				_stored += take;
				if (_stored > n)
					_stored = n;
				Produce();
			}
		}

		private void ResetFft()
		{
			_stored = 0;
			_ringW = 0;
			_absWrite = 0;
			/* Hop equals the FFT length, so the first column ends on sample FftN. */
			_absFft = 0;
		}

		private void Produce()
		{
			if (_rate <= 0)
				return;
			int hop = FftN;
			while (_absWrite >= _absFft + hop && _absFft + hop >= FftN)
			{
				long end = _absFft + hop;
				long start = end - FftN;
				long oldest = _absWrite - _stored;
				if (start < oldest)
				{
					_absFft = _absWrite;
					break;
				}
				CopyFrame(start);
				_absFft = end;
				Emit();
			}
			const int maxKeep = 2048;
			if (_history.Count > maxKeep)
			{
				int drop = _history.Count - maxKeep;
				_history.RemoveRange(0, drop);
			}
		}

		private void CopyFrame(long startAbs)
		{
			long oldest = _absWrite - _stored;
			int n = _ring.Length;
			int index = _ringW - _stored;
			if (index < 0)
				index += n;
			long skip = startAbs - oldest;
			index += (int)skip;
			index %= n;
			if (index < 0)
				index += n;
			float dc = 0.0f;
			for (int i = 0; i < FftN; i++)
			{
				_re[i] = _ring[index];
				dc += _re[i];
				index++;
				if (index >= n)
					index = 0;
			}
			dc /= FftN;
			for (int i = 0; i < FftN; i++)
			{
				_re[i] = (_re[i] - dc) * _window[i];
				_im[i] = 0.0f;
			}
			Fft(_re, _im);
			for (int i = 0; i < FftN / 2; i++)
			{
				float mag2 = _re[i] * _re[i] + _im[i] * _im[i];
				if (i > 0)
					mag2 *= 2.0f;
				float norm = mag2 / FftN;
				if (norm < 1e-12f)
					norm = 1e-12f;
				_power[i] = 10.0f * (float)Math.Log10(norm);
			}
		}

		private void Emit()
		{
			float binHz = (float)_rate / FftN;
			if (!(binHz > 0.0f))
				return;
			int nyquist = FftN / 2 - 1;
			int first = (int)Math.Round(_lowHz / binHz);
			int last = (int)Math.Round(_highHz / binHz);
			if (first < 1)
				first = 1;
			if (last > nyquist)
				last = nyquist;
			if (last < first)
				last = first;
			int bins = last - first + 1;
			float[] slice = new float[bins];
			float peak = -200.0f;
			int peakBin = first;
			for (int i = 0; i < bins; i++)
			{
				float p = _power[first + i];
				if (float.IsNaN(p) || float.IsInfinity(p))
					p = -120.0f;
				slice[i] = p;
				if (p > peak)
				{
					peak = p;
					peakBin = first + i;
				}
			}
			float noise = NoiseFloor(slice);
			int decodeBin = (int)Math.Round(_decodeHz / binHz);
			if (decodeBin < 1)
				decodeBin = 1;
			if (decodeBin > nyquist)
				decodeBin = nyquist;
			float decode = -200.0f;
			for (int b = decodeBin - 1; b <= decodeBin + 1; b++)
			{
				if (b < 0 || b >= FftN / 2)
					continue;
				if (_power[b] > decode)
					decode = _power[b];
			}

			CwxSpectrumColumn col = new CwxSpectrumColumn();
			col.Power = slice;
			col.FirstBin = first;
			col.BinHz = binHz;
			col.LowHz = _lowHz;
			col.HighHz = _highHz;
			col.NoiseDb = noise;
			col.DecodeDb = decode;
			col.TimingBinWidth = (float)_rate / FftN;
			col.PeakHz = peakBin * binHz;
			_history.Add(col);
			_pending.Add(col);
		}

		private float NoiseFloor(float[] spectrum)
		{
			_noiseSort.Clear();
			if (spectrum == null || spectrum.Length == 0)
				return -110.0f;
			for (int i = 0; i < spectrum.Length; i++)
			{
				float v = spectrum[i];
				if (!float.IsNaN(v) && !float.IsInfinity(v))
					_noiseSort.Add(v);
			}
			if (_noiseSort.Count == 0)
				return -110.0f;
			_noiseSort.Sort();
			int idx = _noiseSort.Count * 2 / 5;
			if (idx >= _noiseSort.Count)
				idx = _noiseSort.Count - 1;
			if (idx < 0)
				idx = 0;
			return _noiseSort[idx];
		}

		private static void Fft(float[] re, float[] im)
		{
			int n = re.Length;
			for (int i = 1, j = 0; i < n; i++)
			{
				int bit = n >> 1;
				for (; j >= bit; bit >>= 1)
					j ^= bit;
				j ^= bit;
				if (i < j)
				{
					float tr = re[i];
					re[i] = re[j];
					re[j] = tr;
					float ti = im[i];
					im[i] = im[j];
					im[j] = ti;
				}
			}
			for (int len = 2; len <= n; len <<= 1)
			{
				double ang = 2.0 * Math.PI / len;
				float wlenRe = (float)Math.Cos(ang);
				float wlenIm = (float)Math.Sin(ang);
				for (int i = 0; i < n; i += len)
				{
					float wr = 1.0f;
					float wi = 0.0f;
					int half = len >> 1;
					for (int j = 0; j < half; j++)
					{
						int a = i + j;
						int b = a + half;
						float vr = re[b] * wr - im[b] * wi;
						float vi = re[b] * wi + im[b] * wr;
						float ur = re[a];
						float ui = im[a];
						re[a] = ur + vr;
						im[a] = ui + vi;
						re[b] = ur - vr;
						im[b] = ui - vi;
						float nwr = wr * wlenRe - wi * wlenIm;
						wi = wr * wlenIm + wi * wlenRe;
						wr = nwr;
					}
				}
			}
		}
	}
}
