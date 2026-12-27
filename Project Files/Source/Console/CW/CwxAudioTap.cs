//=================================================================
// CwxAudioTap.cs
// Copy of RX1 channel audio after the Thetis receiver filter.
// The DSP thread writes; the CWX form reads on its timer.
//=================================================================

namespace Thetis
{
	public static class CwxAudioTap
	{
		public static volatile bool Active;

		private static readonly object Gate = new object();
		private static readonly float[] Ring = new float[131072];
		private static int _w;
		private static int _count;
		private static int _rate = 48000;
		private static int _frames = 64;
		private static bool _known;

		public static int Rate
		{
			get
			{
				lock (Gate)
					return _rate;
			}
		}

		public static void SetEnabled(bool enable)
		{
			Active = enable;
			cmaster.SetCwxAudioTap(enable);
		}

		// Called on the UI thread. The radio callback must not call back into
		// ChannelMaster, and it must not wait if the UI holds the ring.
		public static void SetFormat(int rate, int frames)
		{
			if (rate <= 0 || frames < 1 || frames > 8192)
				return;
			lock (Gate)
			{
				if (rate != _rate)
				{
					_w = 0;
					_count = 0;
					_rate = rate;
				}
				_frames = frames;
				_known = true;
			}
		}

		public static unsafe void Copy(double* interleaved)
		{
			if (!Active || interleaved == null)
				return;
			if (!System.Threading.Monitor.TryEnter(Gate, 0))
				return;
			try
			{
				if (!_known)
					return;
				int frames = _frames;
				int n = Ring.Length;
				int w = _w;
				for (int i = 0; i < frames; i++)
				{
					Ring[w] = (float)interleaved[i * 2];
					w++;
					if (w >= n)
						w = 0;
				}
				_w = w;
				_count += frames;
				if (_count > n)
					_count = n;
			}
			finally
			{
				System.Threading.Monitor.Exit(Gate);
			}
		}

		public static int Read(float[] dst, int max)
		{
			if (dst == null || max <= 0)
				return 0;
			lock (Gate)
			{
				int n = _count;
				if (n > max)
					n = max;
				if (n > dst.Length)
					n = dst.Length;
				if (n <= 0)
					return 0;
				int start = _w - _count;
				int ring = Ring.Length;
				if (start < 0)
					start += ring;
				for (int i = 0; i < n; i++)
				{
					dst[i] = Ring[start];
					start++;
					if (start >= ring)
						start = 0;
				}
				_count -= n;
				return n;
			}
		}
	}
}
