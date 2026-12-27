//=================================================================
// CwskMorseDecoder.cs
// Live wrapper around the CWsk channel decoder in CW\native.
// The native library is the decoder from cw_skim_test.
//=================================================================

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Thetis
{
	/// <summary>
	/// CWsk Morse decoder. Feed real receiver audio. Text is the
	/// characters the decoder has committed.
	/// </summary>
	public sealed class CwskMorseDecoder : IDisposable
	{
		private static int _load;

		private IntPtr _dec;
		private readonly byte[] _out = new byte[512];
		private readonly byte[] _previewBuf = new byte[32];
		private readonly StringBuilder _text = new StringBuilder();
		private string _preview = "";
		private double _rate;
		private double _pitch;
		private double _bandwidth;
		private bool _disposed;

		public static bool Available
		{
			get
			{
				EnsureLoaded();
				return _load == 1;
			}
		}

		public string Text
		{
			get
			{
				if (_preview.Length == 0)
					return _text.ToString();
				return _text.ToString() + _preview;
			}
		}

		public void Reset()
		{
			DestroyDecoder();
			_text.Length = 0;
			_preview = "";
			_rate = 0;
			_pitch = 0;
			_bandwidth = 0;
		}

		/// <summary>
		/// Retune when the sample rate, CW pitch, or decoder bandwidth changes.
		/// The copy already on screen is kept.
		/// </summary>
		public void SetSignal(double sampleRate, double pitchHz, double bandwidthHz)
		{
			if (_disposed || !Available)
				return;
			if (sampleRate < 100.0)
				return;
			if (_dec != IntPtr.Zero &&
				Math.Abs(_rate - sampleRate) < 0.5 &&
				Math.Abs(_pitch - pitchHz) < 0.5 &&
				Math.Abs(_bandwidth - bandwidthHz) < 0.5)
				return;
			DestroyDecoder();
			_rate = sampleRate;
			_pitch = pitchHz;
			_bandwidth = bandwidthHz;
			_dec = cw_decoder_create(sampleRate, pitchHz, bandwidthHz, 0);
		}

		public void Process(float[] samples, int count)
		{
			if (_disposed || _dec == IntPtr.Zero || samples == null || count <= 0)
				return;
			if (count > samples.Length)
				count = samples.Length;
			int got = cw_decoder_process(_dec, samples, count, _out, _out.Length);
			if (got > 0)
			{
				if (got >= _out.Length)
					got = _out.Length - 1;
				_text.Append(Encoding.ASCII.GetString(_out, 0, got));
				if (_text.Length > 4000)
					_text.Remove(0, _text.Length - 2000);
			}
			int peek = cw_decoder_preview(_dec, _previewBuf, _previewBuf.Length);
			if (peek < 0)
				peek = 0;
			if (peek >= _previewBuf.Length)
				peek = _previewBuf.Length - 1;
			_preview = peek == 0 ? "" : Encoding.ASCII.GetString(_previewBuf, 0, peek);
		}

		public void Dispose()
		{
			if (_disposed)
				return;
			_disposed = true;
			DestroyDecoder();
		}

		private void DestroyDecoder()
		{
			if (_dec == IntPtr.Zero)
				return;
			cw_decoder_destroy(_dec);
			_dec = IntPtr.Zero;
		}

		private static void EnsureLoaded()
		{
			if (_load != 0)
				return;
			try
			{
				string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
				string path = Path.Combine(dir ?? "", "cwskimmer.dll");
				if (File.Exists(path) && LoadLibrary(path) != IntPtr.Zero)
					_load = 1;
				else
					_load = -1;
			}
			catch
			{
				_load = -1;
			}
		}

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern IntPtr LoadLibrary(string path);

		[DllImport("cwskimmer.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern IntPtr cw_decoder_create(double sampleRate, double pitchHz, double bandwidthHz, int iq);

		[DllImport("cwskimmer.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern void cw_decoder_destroy(IntPtr decoder);

		[DllImport("cwskimmer.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int cw_decoder_process(IntPtr decoder, float[] samples, int count, byte[] output, int outputCap);

		[DllImport("cwskimmer.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int cw_decoder_preview(IntPtr decoder, byte[] output, int outputCap);
	}
}
