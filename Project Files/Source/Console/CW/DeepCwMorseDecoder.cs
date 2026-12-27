//=================================================================
// DeepCwMorseDecoder.cs
// Live wrapper around the DeepCW ONNX decoder in CW\native\deepcw.
// The model reads mono audio. Receiver audio is shifted so the CW
// pitch sits in the middle of the model band, then resampled.
//=================================================================

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Thetis
{
	/// <summary>
	/// DeepCW Morse decoder. Feed real receiver audio. Text is the
	/// transcript since the last reset, with copy kept across a retune.
	/// </summary>
	public sealed class DeepCwMorseDecoder : IDisposable
	{
		private static int _load;

		private IntPtr _api;
		private readonly byte[] _textBuf = new byte[4096];
		private readonly byte[] _noteBuf = new byte[512];
		private string _kept = "";
		private string _native = "";
		private string _note = "";
		private int _ready = -1;
		private double _rate;
		private double _pitch;
		private bool _started;
		private bool _disposed;

		public static bool Available
		{
			get
			{
				EnsureLoaded();
				return _load == 1;
			}
		}

		public bool Ready
		{
			get { return _ready == 1; }
		}

		public string Note
		{
			get { return _note; }
		}

		public string Text
		{
			get
			{
				if (_kept.Length == 0)
					return _native;
				if (_native.Length == 0)
					return _kept;
				return _kept + _native;
			}
		}

		/// <summary>
		/// Load the model the first time DeepCW is selected. Later calls
		/// do nothing. The load itself continues on the decoder thread.
		/// </summary>
		public void EnsureStarted()
		{
			if (_disposed || _started || !Available)
				return;
			_started = true;
			string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
			string model = Path.Combine(dir ?? "", "models", "model.onnx");
			string meta = Path.Combine(dir ?? "", "models", "model.onnx.json");
			_api = deepcw_api_create(model, meta);
			_rate = 0;
			_pitch = 0;
			Poll();
		}

		public void Reset()
		{
			_kept = "";
			_native = "";
			if (_api == IntPtr.Zero)
				return;
			deepcw_api_reset(_api);
		}

		/// <summary>
		/// Retune when the sample rate or CW pitch changes. Copy already
		/// on screen is kept. The model transcript starts again.
		/// </summary>
		public void SetSignal(double sampleRate, double pitchHz)
		{
			if (_disposed || _api == IntPtr.Zero)
				return;
			if (sampleRate < 100.0)
				return;
			if (Math.Abs(_rate - sampleRate) < 0.5 && Math.Abs(_pitch - pitchHz) < 0.5)
				return;
			Poll();
			if (_native.Length > 0)
			{
				string shown = Text;
				if (shown.Length > 4000)
					shown = shown.Substring(shown.Length - 2000);
				_kept = shown;
				_native = "";
			}
			_rate = sampleRate;
			_pitch = pitchHz;
			deepcw_api_tune(_api, sampleRate, pitchHz);
		}

		public void Process(float[] samples, int count)
		{
			if (_disposed || _api == IntPtr.Zero || samples == null || count <= 0)
				return;
			if (count > samples.Length)
				count = samples.Length;
			deepcw_api_process(_api, samples, count);
		}

		public void Poll()
		{
			if (_disposed || _api == IntPtr.Zero)
				return;
			_ready = deepcw_api_status(_api, _noteBuf, _noteBuf.Length);
			_note = CString(_noteBuf);
			_native = CString(_textBuf, deepcw_api_text(_api, _textBuf, _textBuf.Length));
		}

		public void Dispose()
		{
			if (_disposed)
				return;
			_disposed = true;
			if (_api == IntPtr.Zero)
				return;
			deepcw_api_destroy(_api);
			_api = IntPtr.Zero;
		}

		private static string CString(byte[] buf)
		{
			int n = 0;
			while (n < buf.Length && buf[n] != 0)
				n++;
			if (n == 0)
				return "";
			return Encoding.ASCII.GetString(buf, 0, n);
		}

		private static string CString(byte[] buf, int n)
		{
			if (n < 0)
				n = 0;
			if (n > buf.Length)
				n = buf.Length;
			while (n > 0 && buf[n - 1] == 0)
				n--;
			if (n == 0)
				return "";
			return Encoding.ASCII.GetString(buf, 0, n);
		}

		private static void EnsureLoaded()
		{
			if (_load != 0)
				return;
			try
			{
				string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
				string path = Path.Combine(dir ?? "", "deepcw.dll");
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

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern IntPtr deepcw_api_create(string modelPath, string metadataPath);

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern void deepcw_api_destroy(IntPtr api);

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int deepcw_api_status(IntPtr api, byte[] note, int noteCap);

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern void deepcw_api_tune(IntPtr api, double sampleRate, double pitchHz);

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern void deepcw_api_reset(IntPtr api);

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern void deepcw_api_process(IntPtr api, float[] samples, int count);

		[DllImport("deepcw.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int deepcw_api_text(IntPtr api, byte[] buf, int cap);
	}
}
