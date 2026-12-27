//=================================================================
// SpectrumMorseDecoder.cs
// C# port of cw-skimmer gui/spectrummorsewindow.cpp (Spectrum decoder).
// A waterfall column is key-down when it is a lit trace and key-up when
// it is black or in the near-black foot of the gray ramp. A character is
// copied only after six dahs of newer spectrum have been drawn.
//=================================================================

using System;
using System.Collections.Generic;

namespace Thetis
{
	/// <summary>
	/// Headless Spectrum CW decoder. Feed one waterfall column at a time.
	/// </summary>
	public sealed class SpectrumMorseDecoder
	{
		private struct Column
		{
			public double TSec;
			public bool On;
		}

		private struct Run
		{
			public bool On;
			public double Sec;
		}

		private struct Timing
		{
			public double Dit;
			public double DahCut;
			public double LetterCut;
			public double WordCut;
			public bool Ok;
		}

		private struct LengthBin
		{
			public int Count;
			public double Lo;
			public double Hi;
		}

		/* Same ramp as the spectrum display. The visible white trace sits at
		   noise+16 dB. Once the key is down it stays down until noise+12.5 dB,
		   so a one-column dip just under the white level does not split a mark. */
		private const float TraceAttackDb = 16.0f;
		private const float TraceReleaseDb = 12.5f;

		private static readonly string[] Patterns = new string[]
		{
			".-", "-...", "-.-.", "-..", ".", "..-.", "--.", "....",
			"..", ".---", "-.-", ".-..", "--", "-.", "---", ".--.",
			"--.-", ".-.", "...", "-", "..-", "...-", ".--", "-..-",
			"-.--", "--..",
			"-----", ".----", "..---", "...--", "....-", ".....", "-....", "--...",
			"---..", "----."
		};

		private static readonly char[] Letters = new char[]
		{
			'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H',
			'I', 'J', 'K', 'L', 'M', 'N', 'O', 'P',
			'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'X',
			'Y', 'Z',
			'0', '1', '2', '3', '4', '5', '6', '7',
			'8', '9'
		};

		private readonly List<Column> _hist = new List<Column>();
		private readonly List<Run> _done = new List<Run>();
		private int _next;
		private double _nowSec;
		private bool _haveState;
		private bool _isOn;
		private bool _sawMark;
		private double _stateStartSec;
		private double _unitSeconds = 0.24;
		private bool _unitCalibrated;
		private int _columns;
		private double _columnSec = 1024.0 / 48000.0;
		private bool _latchedOn;
		private string _text = "";
		private string _sealed = "";

		public string Text
		{
			get { return _text; }
		}

		public void Clear()
		{
			_text = "";
			_sealed = "";
			_hist.Clear();
			_next = 0;
			_done.Clear();
			_nowSec = 0.0;
			_haveState = false;
			_isOn = false;
			_sawMark = false;
			_stateStartSec = 0.0;
			_unitSeconds = 0.24;
			_unitCalibrated = false;
			_columns = 0;
			_columnSec = 1024.0 / 48000.0;
			_latchedOn = false;
		}

		/// <summary>
		/// One waterfall column at the tuned frequency.
		/// binWidthHz is the Spectrum column rate: period is 1/binWidth when it is above 20 Hz.
		/// </summary>
		public void Feed(float powerDb, float noiseFloorDb, float binWidthHz)
		{
			if (!(binWidthHz > 1.0f) || !IsFinite(powerDb))
				return;

			double period = ColumnPeriodSec(binWidthHz);
			_columnSec = period;
			if (_columns > 0)
				_nowSec += period;
			_columns++;

			Column col;
			col.TSec = _nowSec;
			col.On = TraceOn(powerDb, noiseFloorDb, _latchedOn);
			_latchedOn = col.On;
			_hist.Add(col);

			double keepBefore = _nowSec - 60.0;
			while (_hist.Count > 2 && _next > 0 && _hist[0].TSec < keepBefore)
			{
				_hist.RemoveAt(0);
				_next--;
			}

			double cursor = _nowSec - LagSec();
			while (_next < _hist.Count && _hist[_next].TSec <= cursor)
			{
				Column sample = _hist[_next];
				if (!_haveState)
				{
					_haveState = true;
					_isOn = sample.On;
					_stateStartSec = sample.TSec;
					_sawMark = sample.On;
				}
				else if (sample.On != _isOn)
				{
					double dur = sample.TSec - _stateStartSec;
					if (_isOn)
					{
						if (dur >= 0.015)
						{
							PushRun(true, dur);
							_sawMark = true;
						}
					}
					else if (_sawMark && dur >= 0.015)
					{
						PushRun(false, dur);
					}
					_isOn = sample.On;
					_stateStartSec = sample.TSec;
				}
				_next++;
			}
			Publish(cursor);
		}

		private static bool TraceOn(float powerDb, float noiseFloorDb, bool latchedOn)
		{
			if (!IsFinite(powerDb))
				return false;
			float floorDb = Math.Max(-110.0f, noiseFloorDb);
			float need = latchedOn ? TraceReleaseDb : TraceAttackDb;
			return powerDb >= floorDb + need;
		}

		private static double ColumnPeriodSec(float binWidthHz)
		{
			if (binWidthHz > 20.0f)
				return 1.0 / binWidthHz;
			return 0.0107;
		}

		private double LagSec()
		{
			/* Six dahs (18 dit-times). Until the speed is known, wait at 5 WPM. */
			double dit = _unitCalibrated ? Math.Max(0.040, _unitSeconds) : 0.24;
			return 18.0 * dit;
		}

		private void PushRun(bool on, double seconds)
		{
			Run run;
			run.On = on;
			run.Sec = seconds;
			_done.Add(run);
		}

		private void SealOldest()
		{
			if (_done.Count <= 4000)
				return;
			Timing timing = Measure(_done);
			if (!timing.Ok)
				return;
			int cut = -1;
			int limit = _done.Count / 2;
			for (int i = 800; i < limit; i++)
			{
				if (!_done[i].On && _done[i].Sec >= timing.LetterCut)
					cut = i;
			}
			if (cut < 0)
				return;
			List<Run> old = _done.GetRange(0, cut + 1);
			_done.RemoveRange(0, cut + 1);
			_sealed += DecodeRuns(old, timing);
		}

		private Timing Measure(List<Run> runs)
		{
			Timing timing = new Timing();
			double quantum = (_columnSec > 0.005) ? _columnSec : (1024.0 / 48000.0);
			List<double> marks = new List<double>();
			List<double> gaps = new List<double>();
			List<LengthBin> markHist = new List<LengthBin>();
			List<LengthBin> gapHist = new List<LengthBin>();
			for (int i = 0; i < runs.Count; i++)
			{
				Run run = runs[i];
				if (run.Sec < 0.015 || run.Sec >= 2.5)
					continue;
				int bin = LengthBinIndex(run.Sec, quantum);
				if (run.On)
				{
					marks.Add(run.Sec);
					NoteBin(markHist, bin, run.Sec);
				}
				else
				{
					gaps.Add(run.Sec);
					NoteBin(gapHist, bin, run.Sec);
				}
			}
			if (marks.Count < 3)
				return timing;

			List<int> markPeaks = HistogramPeaks(markHist, marks.Count);
			int ditBin = -1;
			int dahBin = -1;
			double bestScore = 0.0;
			for (int a = 0; a < markPeaks.Count; a++)
			{
				int lo = markPeaks[a];
				for (int b = 0; b < markPeaks.Count; b++)
				{
					int hi = markPeaks[b];
					if (hi <= lo)
						continue;
					double ratio = (double)hi / (double)lo;
					if (ratio < 1.95 || ratio > 5.0)
						continue;
					double score = Math.Abs(Math.Log(ratio / 3.0));
					if (ditBin < 0 || score < bestScore)
					{
						bestScore = score;
						ditBin = lo;
						dahBin = hi;
					}
				}
			}

			double dit = 0.0;
			double dahCut = 0.0;
			if (ditBin > 0 && dahBin > ditBin)
			{
				double valley = 0.5 * (ditBin + dahBin);
				List<double> ditVals = new List<double>();
				List<double> dahVals = new List<double>();
				for (int i = 0; i < marks.Count; i++)
				{
					double sec = marks[i];
					int bin = LengthBinIndex(sec, quantum);
					if ((double)bin < valley)
						ditVals.Add(sec);
					else if ((double)bin > valley)
						dahVals.Add(sec);
				}
				dit = ditVals.Count == 0 ? ditBin * quantum : MedianOf(ditVals);
				if (ditVals.Count > 0 && dahVals.Count > 0)
				{
					double ditHi = ditVals[0];
					for (int i = 1; i < ditVals.Count; i++)
						if (ditVals[i] > ditHi) ditHi = ditVals[i];
					double dahLo = dahVals[0];
					for (int i = 1; i < dahVals.Count; i++)
						if (dahVals[i] < dahLo) dahLo = dahVals[i];
					dahCut = 0.5 * (ditHi + dahLo);
				}
				else
				{
					dahCut = valley * quantum;
				}
			}
			else
			{
				dit = MedianOf(marks);
				dahCut = dit * 2.0;
			}
			if (dit < 0.020 || dit > 1.2)
				return timing;

			List<int> gapPeaks = HistogramPeaks(gapHist, gaps.Count);
			int elementBin = -1;
			int letterBin = -1;
			int wordBin = -1;
			for (int i = 0; i < gapPeaks.Count; i++)
			{
				int bin = gapPeaks[i];
				double units = (bin * quantum) / dit;
				if (elementBin < 0 && units >= 0.22 && units <= 1.8)
				{
					elementBin = bin;
					continue;
				}
				if (letterBin < 0 && (elementBin < 0 || bin > elementBin) &&
					units >= 1.45 && units <= 4.6)
				{
					letterBin = bin;
					continue;
				}
				if (wordBin < 0 && (letterBin < 0 || bin > letterBin) &&
					units >= 3.8 && units <= 14.0)
				{
					wordBin = bin;
					continue;
				}
			}

			double letterCut = EdgeCut(gapHist, elementBin, letterBin, dit * 2.0, quantum);
			int wordLo = letterBin >= 0 ? letterBin : elementBin;
			double wordCut = EdgeCut(gapHist, wordLo, wordBin, Math.Max(letterCut * 2.2, dit * 5.0), quantum);
			if (wordCut <= letterCut)
				wordCut = letterCut * 2.2;

			timing.Dit = dit;
			timing.DahCut = dahCut;
			timing.LetterCut = letterCut;
			timing.WordCut = wordCut;
			timing.Ok = true;
			return timing;
		}

		private static double EdgeCut(List<LengthBin> gapHist, int loBin, int hiBin, double fallback, double quantum)
		{
			if (loBin < 0 || hiBin < 0)
				return fallback;
			double mid = 0.5 * (loBin + hiBin);
			double loMax = -1.0;
			double hiMin = 1.0e9;
			for (int bin = 0; bin < gapHist.Count; bin++)
			{
				if (gapHist[bin].Count <= 0)
					continue;
				if (bin <= mid)
					loMax = Math.Max(loMax, gapHist[bin].Hi);
				else
					hiMin = Math.Min(hiMin, gapHist[bin].Lo);
			}
			if (loMax > 0.0 && hiMin < 1.0e8)
				return 0.5 * (loMax + hiMin);
			return mid * quantum;
		}

		private string DecodeRuns(List<Run> runs, Timing timing)
		{
			string text = "";
			List<double> marks = new List<double>();
			for (int i = 0; i < runs.Count; i++)
			{
				Run run = runs[i];
				if (run.On)
				{
					if (run.Sec >= 0.015)
						marks.Add(run.Sec);
					continue;
				}
				if (marks.Count == 0 || run.Sec < timing.LetterCut)
					continue;
				string pattern = "";
				for (int m = 0; m < marks.Count; m++)
					pattern += (marks[m] >= timing.DahCut) ? "-" : ".";
				char ch = MorseChar(pattern);
				text += (ch == '\0') ? "?" : ch.ToString();
				marks.Clear();
				if (run.Sec >= timing.WordCut)
					text += " ";
			}
			return text;
		}

		private void Publish(double cursorSec)
		{
			SealOldest();
			Timing timing = Measure(_done);
			if (!timing.Ok)
				return;
			if (!_unitCalibrated)
			{
				_unitSeconds = timing.Dit;
				_unitCalibrated = true;
			}
			else
			{
				_unitSeconds = 0.85 * _unitSeconds + 0.15 * timing.Dit;
			}

			List<Run> view = new List<Run>(_done);
			if (_haveState && !_isOn && _sawMark)
			{
				double gap = cursorSec - _stateStartSec;
				if (gap >= 0.015)
				{
					Run tail;
					tail.On = false;
					tail.Sec = gap;
					view.Add(tail);
				}
			}
			SetText(_sealed + DecodeRuns(view, timing));
		}

		private void SetText(string text)
		{
			if (text == _text)
				return;
			_text = text;
			if (_text.Length > 8000)
			{
				int drop = _text.Length - 6000;
				_text = _text.Substring(drop);
				if (_sealed.Length >= drop)
					_sealed = _sealed.Substring(drop);
				else
					_sealed = "";
			}
		}

		private static char MorseChar(string pattern)
		{
			for (int i = 0; i < Patterns.Length; i++)
			{
				if (Patterns[i] == pattern)
					return Letters[i];
			}
			return '\0';
		}

		private static int LengthBinIndex(double sec, double quantum)
		{
			int b = (int)Math.Round(sec / quantum);
			return b < 1 ? 1 : b;
		}

		private static void NoteBin(List<LengthBin> hist, int bin, double sec)
		{
			while (hist.Count <= bin)
				hist.Add(new LengthBin());
			LengthBin slot = hist[bin];
			if (slot.Count == 0)
			{
				slot.Lo = sec;
				slot.Hi = sec;
			}
			else
			{
				slot.Lo = Math.Min(slot.Lo, sec);
				slot.Hi = Math.Max(slot.Hi, sec);
			}
			slot.Count++;
			hist[bin] = slot;
		}

		private static List<int> HistogramPeaks(List<LengthBin> hist, int total)
		{
			List<int> peaks = new List<int>();
			if (total <= 0 || hist.Count == 0)
				return peaks;
			int thresh = Math.Max(3, (int)Math.Round(0.05 * total));
			int first = -1;
			int last = -1;
			for (int i = 0; i < hist.Count; i++)
			{
				if (hist[i].Count > 0)
				{
					if (first < 0)
						first = i;
					last = i;
				}
			}
			if (first < 0)
				return peaks;
			for (int k = first; k <= last; k++)
			{
				int count = hist[k].Count;
				if (count < thresh)
					continue;
				int left = (k > 0) ? hist[k - 1].Count : 0;
				int right = (k + 1 < hist.Count) ? hist[k + 1].Count : 0;
				if (count >= left && count > right)
					peaks.Add(k);
			}
			if (peaks.Count == 0)
			{
				int best = first;
				for (int k = first; k <= last; k++)
				{
					if (hist[k].Count > hist[best].Count)
						best = k;
				}
				peaks.Add(best);
			}
			return peaks;
		}

		private static double MedianOf(List<double> values)
		{
			if (values.Count == 0)
				return 0.0;
			List<double> v = new List<double>(values);
			v.Sort();
			int n = v.Count;
			if ((n % 2) == 1)
				return v[n / 2];
			return 0.5 * (v[n / 2 - 1] + v[n / 2]);
		}

		private static bool IsFinite(float x)
		{
			return !float.IsNaN(x) && !float.IsInfinity(x);
		}
	}

	/// <summary>
	/// The printed copy is one line. New characters enter on the right.
	/// Once the line is full, the leftmost character is dropped.
	/// </summary>
	public static class CwxCopyLine
	{
		public static string Fit(string text, int capacity)
		{
			if (capacity <= 0 || string.IsNullOrEmpty(text))
				return "";
			if (text.Length <= capacity)
				return text;
			return text.Substring(text.Length - capacity);
		}
	}

	/// <summary>
	/// Clears the decoded line when the radio tune frequency changes.
	/// The first sample only records the frequency.
	/// </summary>
	public sealed class CwxTuneGate
	{
		private bool _have;
		private long _hz;

		public bool Changed(long hz)
		{
			if (!_have)
			{
				_have = true;
				_hz = hz;
				return false;
			}
			if (hz == _hz)
				return false;
			_hz = hz;
			return true;
		}
	}
}
