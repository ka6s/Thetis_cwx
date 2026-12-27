//=================================================================
// CwxDecodeStrip.cs
// Bottom of the CW Memories form. The passband spectrum scrolls
// right to left. Three copy lines sit with it: Spectrum, CWsk,
// and DeepCW. The decoder choice runs one of them, Spectrum and
// CWsk together, or all three.
//=================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Thetis
{
	public enum CwxDecodeMode
	{
		Spectrum = 0,
		Cwsk = 1,
		Both = 2,
		DeepCw = 3,
		All = 4
	}

	public sealed class CwxDecodeStrip : UserControl
	{
		private const int SelectorHeight = 26;
		private const int CopyLineHeight = 48;

		private readonly CwxPassbandSpectrum _spectrum = new CwxPassbandSpectrum();
		private readonly SpectrumMorseDecoder _decoder = new SpectrumMorseDecoder();
		private readonly CwskMorseDecoder _cwsk = new CwskMorseDecoder();
		private readonly DeepCwMorseDecoder _deep = new DeepCwMorseDecoder();
		private readonly CwxTuneGate _tune = new CwxTuneGate();
		private readonly List<CwxSpectrumColumn> _pending = new List<CwxSpectrumColumn>();
		private readonly float[] _audio = new float[8192];
		private readonly Panel _selector;
		private readonly Label _modeLabel;
		private readonly ComboBoxTS _mode;
		private readonly SplitContainer _split;
		private readonly WaterfallPanel _waterfall;
		private readonly CopyPanel _copy;
		private readonly CopyPanel _cwskCopy;
		private readonly CopyPanel _deepCopy;
		private readonly ToolTip _tip = new ToolTip();
		private int _generation = -1;
		private bool _splitPlaced;
		private int _appliedMode = -1;
		private bool _runSpectrum = true;
		private bool _runCwsk;
		private bool _runDeep;
		private bool _stripDisposed;

		public CwxDecodeStrip()
		{
			SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
			SetStyle(ControlStyles.Selectable, false);
			BackColor = Color.FromArgb(28, 28, 28);
			TabStop = false;

			_modeLabel = new Label();
			_modeLabel.Text = "Decoder";
			_modeLabel.ForeColor = Color.Silver;
			_modeLabel.BackColor = Color.FromArgb(28, 28, 28);
			_modeLabel.TextAlign = ContentAlignment.MiddleLeft;
			_modeLabel.AutoSize = false;

			_mode = new ComboBoxTS();
			_mode.Name = "comboCwDecoder";
			_mode.DropDownStyle = ComboBoxStyle.DropDownList;
			_mode.Items.AddRange(new object[] { "Spectrum", "CWsk", "DeepCW", "Both", "All" });
			_mode.TabStop = false;
			_mode.DropDownClosed += new EventHandler(this.ModeDropDownClosed);
			_mode.SelectedIndexChanged += new EventHandler(this.ModeChanged);

			_selector = new Panel();
			_selector.BackColor = Color.FromArgb(28, 28, 28);
			_selector.TabStop = false;
			_selector.Controls.Add(_modeLabel);
			_selector.Controls.Add(_mode);
			_tip.SetToolTip(_mode, "Spectrum, CWsk, or DeepCW runs that decoder. Both runs Spectrum and CWsk. All runs every decoder.");
			_tip.SetToolTip(_modeLabel, "Spectrum, CWsk, or DeepCW runs that decoder. Both runs Spectrum and CWsk. All runs every decoder.");

			_waterfall = new WaterfallPanel();
			_copy = new CopyPanel();
			_copy.SetCaption("Spectrum");
			_cwskCopy = new CopyPanel();
			_cwskCopy.SetCaption("CWSK");
			_cwskCopy.SetLive(false);
			_cwskCopy.SetText("off");
			_deepCopy = new CopyPanel();
			_deepCopy.SetCaption("DeepCW");
			_deepCopy.SetLive(false);
			_deepCopy.SetText("off");

			_split = new QuietSplit();
			_split.Orientation = Orientation.Vertical;
			_split.SplitterWidth = 4;
			_split.BackColor = Color.DimGray;
			_split.TabStop = false;
			_split.IsSplitterFixed = true;
			_split.Panel1.BackColor = Color.Black;
			_split.Panel2.BackColor = Color.Black;
			_split.Panel1.Controls.Add(_waterfall);
			_split.Panel2.Controls.Add(_copy);
			_waterfall.Dock = DockStyle.Fill;
			_copy.Dock = DockStyle.Fill;

			Controls.Add(_split);
			Controls.Add(_cwskCopy);
			Controls.Add(_deepCopy);
			Controls.Add(_selector);
			_mode.SelectedIndex = 0;
		}

		protected override void WndProc(ref Message m)
		{
			if (RefuseFocus(ref m))
				return;
			base.WndProc(ref m);
		}

		private static bool RefuseFocus(ref Message m)
		{
			const int WM_MOUSEACTIVATE = 0x0021;
			const int MA_NOACTIVATE = 3;
			if (m.Msg != WM_MOUSEACTIVATE)
				return false;
			m.Result = (IntPtr)MA_NOACTIVATE;
			return true;
		}

		public string DecodedText
		{
			get { return _decoder.Text; }
		}

		public string CwskText
		{
			get { return _cwsk.Text; }
		}

		public string DeepText
		{
			get { return _deep.Text; }
		}

		/// <summary>
		/// Keep a saved choice that matches one of the decoder entries.
		/// </summary>
		public void EnsureChoice()
		{
			string text = _mode.Text;
			if (text != "Spectrum" && text != "CWsk" && text != "DeepCW" && text != "Both" && text != "All")
				_mode.SelectedIndex = 0;
			else if (_mode.SelectedIndex < 0)
				_mode.SelectedIndex = 0;
			ApplyMode(CurrentMode());
		}

		public void Tick(int filterLow, int filterHigh, int cwPitch, DSPMode mode, long tuneHz)
		{
			ApplyMode(CurrentMode());

			if (_tune.Changed(tuneHz))
			{
				_decoder.Clear();
				_cwsk.Reset();
				_deep.Reset();
				if (_runSpectrum)
					_copy.SetText("");
				if (_runCwsk && CwskMorseDecoder.Available)
					_cwskCopy.SetText("");
				if (_runDeep && DeepCwMorseDecoder.Available)
					_deepCopy.SetText("");
			}

			int lowHz;
			int highHz;
			int decodeHz;
			bool lower = mode == DSPMode.CWL || mode == DSPMode.LSB || mode == DSPMode.DIGL || mode == DSPMode.AM_LSB;
			bool cw = mode == DSPMode.CWL || mode == DSPMode.CWU;
			CwxPassbandSpectrum.MapPassband(filterLow, filterHigh, cwPitch, lower, cw, out lowHz, out highHz, out decodeHz);
			_spectrum.SetPassband(lowHz, highHz, decodeHz);
			_waterfall.SetMarker(decodeHz);
			try
			{
				int liveRate = cmaster.GetChannelOutputRate(0, 0);
				int liveFrames = cmaster.GetBuffSize(liveRate);
				CwxAudioTap.SetFormat(liveRate, liveFrames);
			}
			catch
			{
			}
			int rate = CwxAudioTap.Rate;
			bool cwskLive = _runCwsk && CwskMorseDecoder.Available && rate > 0;
			bool deepLive = _runDeep && DeepCwMorseDecoder.Available && rate > 0;
			if (deepLive)
				_deep.EnsureStarted();
			while (true)
			{
				int n = CwxAudioTap.Read(_audio, _audio.Length);
				if (n <= 0)
					break;
				_spectrum.AppendSamples(_audio, n, rate);
				if (cwskLive)
				{
					_cwsk.SetSignal(rate, decodeHz, highHz - lowHz);
					_cwsk.Process(_audio, n);
				}
				if (deepLive)
				{
					_deep.SetSignal(rate, decodeHz);
					_deep.Process(_audio, n);
				}
			}
			_spectrum.TakePending(_pending);

			bool rebuild = _spectrum.Generation != _generation || _waterfall.NeedsRebuild;
			_generation = _spectrum.Generation;
			if (rebuild)
				_waterfall.Rebuild(_spectrum);
			else
				_waterfall.AppendSpan(_pending);

			if (_runSpectrum)
			{
				for (int i = 0; i < _pending.Count; i++)
				{
					CwxSpectrumColumn col = _pending[i];
					_decoder.Feed(col.DecodeDb, col.NoiseDb, col.TimingBinWidth);
				}
				_copy.SetText(_decoder.Text);
			}
			if (cwskLive)
				_cwskCopy.SetText(_cwsk.Text);
			if (deepLive)
				ShowDeepCopy();
			PlaceSplitter();
		}

		private void ShowDeepCopy()
		{
			_deep.Poll();
			string text = _deep.Text;
			if (text.Length > 0)
			{
				_deepCopy.SetText(text);
				return;
			}
			if (!_deep.Ready)
			{
				string note = _deep.Note;
				_deepCopy.SetText(note.Length == 0 ? "loading" : note);
				return;
			}
			if (_deep.Note.Length > 0)
			{
				_deepCopy.SetText(_deep.Note);
				return;
			}
			_deepCopy.SetText("");
		}

		protected override void OnSizeChanged(EventArgs e)
		{
			base.OnSizeChanged(e);
			LayoutPanes();
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && !_stripDisposed)
			{
				_stripDisposed = true;
				_cwsk.Dispose();
				_deep.Dispose();
				_tip.Dispose();
			}
			base.Dispose(disposing);
		}

		private CwxDecodeMode CurrentMode()
		{
			switch (_mode.Text)
			{
				case "CWsk":
					return CwxDecodeMode.Cwsk;
				case "DeepCW":
					return CwxDecodeMode.DeepCw;
				case "Both":
					return CwxDecodeMode.Both;
				case "All":
					return CwxDecodeMode.All;
				default:
					return CwxDecodeMode.Spectrum;
			}
		}

		private void ApplyMode(CwxDecodeMode mode)
		{
			int token = (int)mode;
			if (token == _appliedMode)
				return;
			_appliedMode = token;
			bool spectrum = mode == CwxDecodeMode.Spectrum || mode == CwxDecodeMode.Both || mode == CwxDecodeMode.All;
			bool cwsk = mode == CwxDecodeMode.Cwsk || mode == CwxDecodeMode.Both || mode == CwxDecodeMode.All;
			bool deep = mode == CwxDecodeMode.DeepCw || mode == CwxDecodeMode.All;
			if (spectrum != _runSpectrum)
			{
				_decoder.Clear();
				_copy.SetText(spectrum ? "" : "off");
				_runSpectrum = spectrum;
			}
			if (cwsk != _runCwsk)
			{
				_cwsk.Reset();
				_runCwsk = cwsk;
			}
			if (deep != _runDeep)
			{
				_deep.Reset();
				_runDeep = deep;
			}
			_copy.SetLive(_runSpectrum);
			bool cwskReady = _runCwsk && CwskMorseDecoder.Available;
			_cwskCopy.SetLive(cwskReady);
			if (!_runCwsk)
				_cwskCopy.SetText("off");
			else if (!CwskMorseDecoder.Available)
				_cwskCopy.SetText("unavailable");
			else
				_cwskCopy.SetText("");
			bool deepReady = _runDeep && DeepCwMorseDecoder.Available;
			_deepCopy.SetLive(deepReady);
			if (!_runDeep)
				_deepCopy.SetText("off");
			else if (!DeepCwMorseDecoder.Available)
				_deepCopy.SetText("unavailable");
			else
				_deepCopy.SetText("");
		}

		private void ModeChanged(object sender, EventArgs e)
		{
			ApplyMode(CurrentMode());
		}

		private void ModeDropDownClosed(object sender, EventArgs e)
		{
			Form form = FindForm();
			if (form != null && form.ActiveControl == _mode)
				form.ActiveControl = null;
		}

		private void LayoutPanes()
		{
			int w = Width;
			int h = Height;
			if (w < 2 || h < 2)
				return;
			_selector.SetBounds(0, 0, w, SelectorHeight);
			_modeLabel.SetBounds(6, 1, 58, SelectorHeight - 2);
			_mode.SetBounds(66, 2, 120, SelectorHeight - 6);
			int linesTop = h - CopyLineHeight * 2;
			int minSplit = SelectorHeight + 40;
			if (linesTop < minSplit)
				linesTop = minSplit;
			int splitH = linesTop - SelectorHeight - 2;
			if (splitH < 20)
				splitH = 20;
			_split.SetBounds(0, SelectorHeight, w, splitH);
			int copyTop = SelectorHeight + splitH + 2;
			if (copyTop > h - CopyLineHeight - 16)
				copyTop = h - CopyLineHeight - 16;
			_cwskCopy.SetBounds(0, copyTop, w, CopyLineHeight);
			int deepTop = copyTop + CopyLineHeight;
			_deepCopy.SetBounds(0, deepTop, w, Math.Max(16, h - deepTop));
			PlaceSplitter();
		}

		private void PlaceSplitter()
		{
			int width = _split.Width;
			if (width < 160)
				return;
			int distance = width / 2;
			try
			{
				if (_splitPlaced && _split.SplitterDistance == distance)
					return;
				_split.Panel1MinSize = 40;
				_split.Panel2MinSize = 40;
				_split.SplitterDistance = distance;
				_splitPlaced = true;
			}
			catch
			{
			}
		}

		/// <summary>
		/// Side-by-side panes that do not take keyboard focus from the CW keyer.
		/// </summary>
		private sealed class QuietSplit : SplitContainer
		{
			public QuietSplit()
			{
				TabStop = false;
				SetStyle(ControlStyles.Selectable, false);
			}

			protected override void WndProc(ref Message m)
			{
				if (RefuseFocus(ref m))
					return;
				base.WndProc(ref m);
			}
		}

		private sealed class WaterfallPanel : Control
		{
			private Bitmap _bmp;
			private int _lowHz;
			private int _highHz;
			private int _decodeHz;
			private readonly Font _labelFont = new Font("Courier New", 8.0f, FontStyle.Regular);

			public WaterfallPanel()
			{
				SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
				SetStyle(ControlStyles.Selectable, false);
				BackColor = Color.Black;
				TabStop = false;
			}

			protected override void WndProc(ref Message m)
			{
				if (RefuseFocus(ref m))
					return;
				base.WndProc(ref m);
			}

			public void SetMarker(int decodeHz)
			{
				if (_decodeHz == decodeHz)
					return;
				_decodeHz = decodeHz;
				Invalidate();
			}

			public bool NeedsRebuild
			{
				get
				{
					if (Width < 2 || Height < 2)
						return false;
					return _bmp == null || _bmp.Width != Width || _bmp.Height != Height;
				}
			}

			public void Rebuild(CwxPassbandSpectrum spectrum)
			{
				_lowHz = spectrum.LowHz;
				_highHz = spectrum.HighHz;
				_decodeHz = spectrum.DecodeHz;
				if (!EnsureBitmap())
				{
					Invalidate();
					return;
				}
				using (Graphics g = Graphics.FromImage(_bmp))
					g.Clear(Color.Black);
				int count = spectrum.HistoryCount;
				int width = _bmp.Width;
				for (int i = 0; i < count; i++)
				{
					int x = CwxPassbandSpectrum.ColumnX(i, count, width);
					if (x >= 0)
						Plot(x, spectrum.History(i), false);
				}
				Invalidate();
			}

			public void Append(CwxSpectrumColumn column)
			{
				if (column == null)
					return;
				_lowHz = (int)column.LowHz;
				_highHz = (int)column.HighHz;
				if (!EnsureBitmap())
					return;
				Plot(_bmp.Width - 1, column, true);
				Invalidate();
			}

			public void AppendSpan(IList<CwxSpectrumColumn> columns)
			{
				if (columns == null || columns.Count == 0)
					return;
				if (columns.Count == 1)
				{
					Append(columns[0]);
					return;
				}
				CwxSpectrumColumn last = columns[columns.Count - 1];
				if (last == null)
					return;
				_lowHz = (int)last.LowHz;
				_highHz = (int)last.HighHz;
				if (!EnsureBitmap())
					return;
				int w = _bmp.Width;
				int h = _bmp.Height;
				int shift = columns.Count;
				if (shift > w)
					shift = w;
				int start = columns.Count - shift;
				int[][] colors = new int[shift][];
				for (int c = 0; c < shift; c++)
				{
					colors[c] = new int[h];
					CwxSpectrumColumn col = columns[start + c];
					if (col == null)
						continue;
					ColumnColors(col, h, colors[c]);
				}
				BitmapData data = _bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
				try
				{
					unsafe
					{
						byte* scan0 = (byte*)data.Scan0;
						int stride = data.Stride;
						for (int y = 0; y < h; y++)
						{
							int* row = (int*)(scan0 + y * stride);
							if (shift < w)
							{
								for (int i = 0; i < w - shift; i++)
									row[i] = row[i + shift];
							}
							for (int c = 0; c < shift; c++)
							{
								int color = colors[c] != null ? colors[c][y] : 0;
								row[w - shift + c] = color | unchecked((int)0xFF000000);
							}
						}
					}
				}
				finally
				{
					_bmp.UnlockBits(data);
				}
				Invalidate();
			}

			private bool EnsureBitmap()
			{
				int w = Width;
				int h = Height;
				if (w < 2 || h < 2)
					return false;
				if (_bmp != null && _bmp.Width == w && _bmp.Height == h)
					return true;
				if (_bmp != null)
					_bmp.Dispose();
				_bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
				return true;
			}

			private void Plot(int x, CwxSpectrumColumn column, bool scrollLeft)
			{
				if (_bmp == null || x < 0 || x >= _bmp.Width)
					return;
				int w = _bmp.Width;
				int h = _bmp.Height;
				int[] colors = new int[h];
				ColumnColors(column, h, colors);
				BitmapData data = _bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
				try
				{
					unsafe
					{
						byte* scan0 = (byte*)data.Scan0;
						int stride = data.Stride;
						for (int y = 0; y < h; y++)
						{
							int* row = (int*)(scan0 + y * stride);
							if (scrollLeft && w > 1)
							{
								for (int i = 0; i < w - 1; i++)
									row[i] = row[i + 1];
							}
							row[x] = colors[y] | unchecked((int)0xFF000000);
						}
					}
				}
				finally
				{
					_bmp.UnlockBits(data);
				}
			}

			private static void ColumnColors(CwxSpectrumColumn column, int height, int[] colors)
			{
				float span = column.HighHz - column.LowHz;
				if (span < 1.0f)
					span = 1.0f;
				float binHz = column.BinHz > 0.0f ? column.BinHz : 1.0f;
				int n = column.Power != null ? column.Power.Length : 0;
				for (int y = 0; y < height; y++)
				{
					float fTop = column.HighHz - span * y / height;
					float fBot = column.HighHz - span * (y + 1) / height;
					if (fBot > fTop)
					{
						float swap = fTop;
						fTop = fBot;
						fBot = swap;
					}
					int bHi = (int)Math.Floor(fTop / binHz);
					int bLo = (int)Math.Floor(fBot / binHz);
					int mid = (int)Math.Round((0.5f * (fTop + fBot)) / binHz);
					if (mid < bLo) bLo = mid;
					if (mid > bHi) bHi = mid;
					int iLo = bLo - column.FirstBin;
					int iHi = bHi - column.FirstBin;
					if (iLo > iHi)
					{
						int swap = iLo;
						iLo = iHi;
						iHi = swap;
					}
					if (n <= 0)
					{
						colors[y] = 0;
						continue;
					}
					if (iHi < 0 || iLo >= n)
					{
						int nearest = iLo < 0 ? 0 : n - 1;
						colors[y] = CwxPassbandSpectrum.PowerToGray(column.Power[nearest], column.NoiseDb);
						continue;
					}
					if (iLo < 0) iLo = 0;
					if (iHi >= n) iHi = n - 1;
					float max = -200.0f;
					for (int i = iLo; i <= iHi; i++)
					{
						if (column.Power[i] > max)
							max = column.Power[i];
					}
					colors[y] = CwxPassbandSpectrum.PowerToGray(max, column.NoiseDb);
				}
			}

			protected override void OnPaint(PaintEventArgs e)
			{
				if (_bmp != null)
					e.Graphics.DrawImageUnscaled(_bmp, 0, 0);
				else
					e.Graphics.Clear(Color.Black);

				if (Height > 4 && _highHz > _lowHz)
				{
					float span = _highHz - _lowHz;
					float frac = (_highHz - _decodeHz) / span;
					int y = (int)(frac * Height);
					if (y < 0) y = 0;
					if (y >= Height) y = Height - 1;
					using (Pen pen = new Pen(Color.FromArgb(140, 200, 60, 60), 1.0f))
						e.Graphics.DrawLine(pen, 0, y, Width, y);
				}

				TextRenderer.DrawText(e.Graphics, _highHz.ToString(), _labelFont,
					new Point(2, 1), Color.Silver, Color.Black);
				string low = _lowHz.ToString();
				Size sz = TextRenderer.MeasureText(low, _labelFont);
				TextRenderer.DrawText(e.Graphics, low, _labelFont,
					new Point(2, Math.Max(0, Height - sz.Height - 1)), Color.Silver, Color.Black);
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing)
				{
					if (_bmp != null)
						_bmp.Dispose();
					_labelFont.Dispose();
				}
				base.Dispose(disposing);
			}
		}

		private sealed class CopyPanel : Control
		{
			private string _text = "";
			private string _caption = "";
			private bool _live = true;
			private readonly Font _font = new Font("Courier New", 16.0f, FontStyle.Bold);
			private readonly Font _captionFont = new Font("Microsoft Sans Serif", 8.25f, FontStyle.Regular);

			public CopyPanel()
			{
				SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
				SetStyle(ControlStyles.Selectable, false);
				BackColor = Color.FromArgb(16, 16, 16);
				ForeColor = Color.FromArgb(242, 242, 242);
				TabStop = false;
			}

			protected override void WndProc(ref Message m)
			{
				if (RefuseFocus(ref m))
					return;
				base.WndProc(ref m);
			}

			public void SetCaption(string caption)
			{
				if (caption == null)
					caption = "";
				if (caption == _caption)
					return;
				_caption = caption;
				Invalidate();
			}

			public void SetLive(bool live)
			{
				if (live == _live)
					return;
				_live = live;
				Invalidate();
			}

			public void SetText(string text)
			{
				if (text == null)
					text = "";
				if (text == _text)
					return;
				_text = text;
				Invalidate();
			}

			protected override void OnPaint(PaintEventArgs e)
			{
				e.Graphics.Clear(BackColor);
				int reserve = 4;
				if (_caption.Length > 0)
				{
					Color capColor = _live ? Color.FromArgb(170, 210, 170) : Color.DimGray;
					Size capSize = TextRenderer.MeasureText(e.Graphics, _caption, _captionFont,
						new Size(int.MaxValue, int.MaxValue),
						TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
					Rectangle capRect = new Rectangle(6, 0, capSize.Width + 4, Height);
					TextRenderer.DrawText(e.Graphics, _caption, _captionFont, capRect, capColor,
						TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
						TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
					reserve = capRect.Right + 6;
				}
				int charWidth = TextRenderer.MeasureText(e.Graphics, "M", _font,
					new Size(int.MaxValue, int.MaxValue),
					TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
				if (charWidth < 1)
					charWidth = 10;
				int capacity = Math.Max(1, (Width - reserve - 8) / charWidth);
				string shown = CwxCopyLine.Fit(_text, capacity);
				Color color = _live ? ForeColor : Color.FromArgb(96, 96, 96);
				Rectangle rect = new Rectangle(reserve, 0, Math.Max(1, Width - reserve - 4), Height);
				TextRenderer.DrawText(e.Graphics, shown, _font, rect, color,
					TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
					TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing)
				{
					_font.Dispose();
					_captionFont.Dispose();
				}
				base.Dispose(disposing);
			}
		}
	}
}
