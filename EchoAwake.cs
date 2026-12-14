using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

// Keeps a Bluetooth speaker's audio stream open with an inaudible signal, so the speaker never
// sees a new stream start and never announces it (Amazon Echo: "Playing from <computer>").
// Built with the C# 5 compiler that ships with Windows: keep the syntax C# 5.
static class EchoAwake
{
    const int Rate = 48000, Channels = 2, BufFrames = Rate; // 1 s buffers
    const uint CALLBACK_EVENT = 0x50000, WHDR_DONE = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WAVEOUTCAPS { public ushort wMid, wPid; public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats; public ushort wChannels, wReserved1; public uint dwSupport; }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser;
        public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }

    [DllImport("winmm.dll")] static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(UIntPtr id, ref WAVEOUTCAPS c, int size);
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, UIntPtr id, ref WAVEFORMATEX f, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

    static readonly int HdrSize = Marshal.SizeOf(typeof(WAVEHDR));
    static readonly int FlagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
    static string logPath;

    static void Log(string m)
    {
        if (logPath != null) File.AppendAllText(logPath, DateTime.Now.ToString("s") + " " + m + Environment.NewLine);
    }

    static string[] DeviceNames()
    {
        var names = new string[waveOutGetNumDevs()];
        for (uint i = 0; i < names.Length; i++)
        {
            var c = new WAVEOUTCAPS();
            names[i] = waveOutGetDevCapsW((UIntPtr)i, ref c, Marshal.SizeOf(c)) == 0 ? c.szPname : "";
        }
        return names;
    }

    // Names are cut to 31 characters, so "Hands-Free" may arrive as "Hands-Fre": match "Hands".
    // The Hands-Free endpoint would switch the speaker into low-quality call mode.
    static int FindDevice(string[] names, string match)
    {
        for (int i = 0; i < names.Length; i++)
            if (names[i].IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0 &&
                names[i].IndexOf("Hands", StringComparison.OrdinalIgnoreCase) < 0) return i;
        return -1;
    }

    // Sound Keeper's "Fluctuate" idea: one sample of +/-1 LSB every 1/50 s, sign alternating, the rest
    // zero. Peak -90 dBFS, RMS about -120 dBFS: below human and animal hearing even at full volume.
    static short[] BuildSignal()
    {
        var s = new short[BufFrames * Channels];
        int period = Rate / 50;
        for (int f = 0, n = 0; f < BufFrames; f += period, n++)
            for (int ch = 0; ch < Channels; ch++) s[f * Channels + ch] = (short)(n % 2 == 0 ? 1 : -1);
        int peak = 0, nonzero = 0;
        foreach (short v in s) { peak = Math.Max(peak, Math.Abs((int)v)); if (v != 0) nonzero++; }
        if (peak != 1 || nonzero != 50 * Channels) throw new InvalidOperationException("signal self-check failed");
        return s;
    }

    static int Main(string[] args)
    {
        string match = "(Echo";
        bool list = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--device" && i + 1 < args.Length) match = args[++i];
            else if (args[i] == "--list") list = true;
            else if (args[i] == "--log") logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EchoAwake.log");
            else { Console.Error.WriteLine("usage: EchoAwake [--device <text>] [--log] [--list]"); return 2; }
        }
        if (list)
        {
            var names = DeviceNames();
            int pick = FindDevice(names, match);
            for (int i = 0; i < names.Length; i++) Console.WriteLine((i == pick ? "* " : "  ") + i + "  " + names[i]);
            if (pick < 0) Console.WriteLine("No output device matches \"" + match + "\". Use --device <part of the name>.");
            return pick < 0 ? 1 : 0;
        }
        bool created;
        using (new Mutex(true, @"Local\EchoAwake", out created))
        {
            if (!created) return 0;
            Run(match, BuildSignal());
        }
        return 0;
    }

    static void Run(string match, short[] signal)
    {
        int bytes = signal.Length * 2;
        var data = new IntPtr[2]; var hdrs = new IntPtr[2];
        for (int b = 0; b < 2; b++)
        {
            data[b] = Marshal.AllocHGlobal(bytes);
            Marshal.Copy(signal, 0, data[b], signal.Length);
            hdrs[b] = Marshal.AllocHGlobal(HdrSize);
        }
        var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = Channels, nSamplesPerSec = Rate,
            nAvgBytesPerSec = Rate * Channels * 2, nBlockAlign = Channels * 2, wBitsPerSample = 16 };
        var ev = new AutoResetEvent(false);
        IntPtr h = IntPtr.Zero; int dev = -1; long done = 0;
        var sinceOpen = new Stopwatch(); var sinceDone = new Stopwatch();

        Action close = () =>
        {
            if (h == IntPtr.Zero) return;
            waveOutReset(h);
            foreach (var hd in hdrs) waveOutUnprepareHeader(h, hd, HdrSize);
            waveOutClose(h); h = IntPtr.Zero;
            Log("closed device " + dev);
        };

        while (true)
        {
            if (h == IntPtr.Zero)
            {
                dev = FindDevice(DeviceNames(), match);
                if (dev < 0 || waveOutOpen(out h, (UIntPtr)(uint)dev, ref fmt, ev.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT) != 0)
                {
                    h = IntPtr.Zero; Thread.Sleep(10000); continue;
                }
                bool ok = true;
                for (int b = 0; b < 2; b++)
                    Marshal.StructureToPtr(new WAVEHDR { lpData = data[b], dwBufferLength = (uint)bytes }, hdrs[b], false);
                for (int b = 0; b < 2 && ok; b++)
                    ok = waveOutPrepareHeader(h, hdrs[b], HdrSize) == 0 && waveOutWrite(h, hdrs[b], HdrSize) == 0;
                done = 0; sinceOpen.Restart(); sinceDone.Restart();
                Log((ok ? "playing on device " : "failed to start device ") + dev);
                if (!ok) { close(); Thread.Sleep(10000); continue; }
            }

            ev.WaitOne(1000);
            foreach (var hd in hdrs)
            {
                if ((Marshal.ReadInt32(hd, FlagsOffset) & WHDR_DONE) == 0) continue;
                done++; sinceDone.Restart();
                if (waveOutWrite(h, hd, HdrSize) != 0) { close(); break; }
            }
            if (h == IntPtr.Zero) continue;

            // A dead device either stops returning buffers or returns them faster than real time.
            if (sinceDone.Elapsed.TotalSeconds > 5 || done > sinceOpen.Elapsed.TotalSeconds + 4)
            {
                close(); Thread.Sleep(2000);
            }
        }
    }
}
