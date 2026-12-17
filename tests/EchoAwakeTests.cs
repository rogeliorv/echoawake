using System;
using System.Runtime.InteropServices;

static class EchoAwakeTests
{
    sealed class RenderBuffer : EchoAwake.IRenderClient, IDisposable
    {
        internal IntPtr Data = Marshal.AllocHGlobal(4096);
        internal int AcquireError, SubmitError, Submissions;
        public int GetBuffer(uint frames, out IntPtr data) { data = Data; return AcquireError; }
        public int ReleaseBuffer(uint frames, uint flags) { Submissions++; return SubmitError; }
        public void Dispose() { Marshal.FreeHGlobal(Data); }
    }

    static int checks;
    static void Assert(bool condition, string message)
    {
        checks++;
        if (!condition) throw new Exception(message);
    }

    static EchoAwake.SignalFormat Format(int rate, int channels, int bits, bool floating, bool extensible, int validBits = -1)
    {
        byte[] bytes = new byte[40];
        Action<int, short> word = (offset, value) => Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, offset, 2);
        word(0, (short)(extensible ? -2 : floating ? 3 : 1));
        word(2, (short)channels);
        Buffer.BlockCopy(BitConverter.GetBytes(rate), 0, bytes, 4, 4);
        word(12, (short)(channels * bits / 8)); word(14, (short)bits);
        if (extensible)
        {
            word(16, 22); word(18, (short)(validBits < 0 ? bits : validBits));
            new Guid(floating ? "00000003-0000-0010-8000-00AA00389B71" :
                "00000001-0000-0010-8000-00AA00389B71").ToByteArray().CopyTo(bytes, 24);
        }
        IntPtr pointer = Marshal.AllocHGlobal(bytes.Length);
        try { Marshal.Copy(bytes, 0, pointer, bytes.Length); return EchoAwake.SignalFormat.Read(pointer); }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    static double Sample(byte[] bytes, int offset, EchoAwake.SignalFormat format)
    {
        if (format.Float) return format.Bits == 32 ? BitConverter.ToSingle(bytes, offset) : BitConverter.ToDouble(bytes, offset);
        if (format.Bits == 16) return BitConverter.ToInt16(bytes, offset) / 32768.0;
        if (format.Bits == 32) return BitConverter.ToInt32(bytes, offset) / 2147483648.0;
        int value = bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16;
        if ((value & 0x800000) != 0) value |= unchecked((int)0xff000000);
        return value / 8388608.0;
    }

    static void Signal(EchoAwake.SignalFormat format)
    {
        byte[] expected = new byte[format.Rate * format.BlockAlign];
        format.Fill(expected, format.Rate, 0);
        int pulses = 0;
        double energy = 0;
        for (int frame = 0; frame < format.Rate; frame++)
        {
            double sample = Sample(expected, frame * format.BlockAlign, format);
            Assert(Math.Abs(sample) <= 1.0 / 32768, "signal exceeded original peak");
            if (sample != 0)
            {
                Assert(sample == (pulses % 2 == 0 ? 1 : -1) / 32768.0, "pulse polarity/amplitude");
                pulses++;
            }
            energy += sample * sample;
            for (int channel = 1; channel < format.Channels; channel++)
                Assert(Sample(expected, frame * format.BlockAlign + channel * format.Bits / 8, format) == sample,
                    "channel signal mismatch");
        }
        Assert(pulses == 50, "expected 50 pulses per second");
        Assert(10 * Math.Log10(energy / format.Rate) < -119, "RMS exceeds original signal");

        byte[] actual = new byte[expected.Length];
        int first = 0;
        while (first < format.Rate)
        {
            int frames = Math.Min(137, format.Rate - first);
            byte[] packet = new byte[frames * format.BlockAlign];
            format.Fill(packet, frames, first);
            packet.CopyTo(actual, first * format.BlockAlign);
            first += frames;
        }
        Assert(Convert.ToBase64String(actual) == Convert.ToBase64String(expected), "phase changed across packets");
        long start = (long)format.Rate * 60 * 60 * 72;
        byte[] late = new byte[format.BlockAlign * 2000];
        format.Fill(late, 2000, start);
        Assert(Sample(late, 0, format) == 1.0 / 32768, "phase failed after 72 hours");
        format.Fill(late, 0, start);
    }

    [STAThread]
    static int Main(string[] args)
    {
        foreach (int rate in new[] { 44100, 48000, 96000 })
            foreach (int channels in new[] { 1, 2, 6 })
                foreach (bool extensible in new[] { false, true })
                {
                    foreach (int bits in new[] { 16, 24, 32 }) Signal(Format(rate, channels, bits, false, extensible));
                    foreach (int bits in new[] { 32, 64 }) Signal(Format(rate, channels, bits, true, extensible));
                }
        bool rejected = false;
        try { Format(48000, 2, 8, false, false); } catch (NotSupportedException) { rejected = true; }
        Assert(rejected, "8-bit output must be rejected rather than increasing amplitude");
        rejected = false;
        try { Format(0, 2, 16, false, false); } catch (NotSupportedException) { rejected = true; }
        Assert(rejected, "invalid sample rate must be rejected");
        foreach (int precision in new[] { 0, 12, 33 })
        {
            rejected = false;
            try { Format(48000, 2, 32, false, true, precision); } catch (NotSupportedException) { rejected = true; }
            Assert(rejected, "unsupported valid PCM precision must be rejected");
        }
        var padded = Format(48000, 2, 32, false, true, 24);
        byte[] paddedSignal = new byte[48000 * padded.BlockAlign];
        padded.Fill(paddedSignal, 48000, 0);
        for (int offset = 0; offset < paddedSignal.Length; offset += 4)
            Assert(paddedSignal[offset] == 0, "unused PCM padding bits must stay zero");
        var format = Format(44100, 2, 32, true, true);
        byte[] signal = new byte[480 * format.BlockAlign];
        long position = 0;
        using (var buffer = new RenderBuffer())
        {
            EchoAwake.Write(buffer, format, signal, 480, ref position);
            byte[] written = new byte[signal.Length];
            Marshal.Copy(buffer.Data, written, 0, written.Length);
            Assert(Convert.ToBase64String(written) == Convert.ToBase64String(signal), "native render buffer contents");
            Assert(position == 480 && buffer.Submissions == 1, "submitted frame accounting");
            buffer.AcquireError = unchecked((int)0x88890004);
            bool invalidated = false;
            try { EchoAwake.Write(buffer, format, signal, 480, ref position); }
            catch (COMException) { invalidated = true; }
            Assert(invalidated && position == 480 && buffer.Submissions == 1, "acquire invalidation must trigger recovery");
            buffer.AcquireError = 0; buffer.SubmitError = unchecked((int)0x88890004);
            invalidated = false;
            try { EchoAwake.Write(buffer, format, signal, 480, ref position); }
            catch (COMException) { invalidated = true; }
            Assert(invalidated && position == 480 && buffer.Submissions == 2, "submit invalidation must trigger recovery");
        }
        Console.WriteLine("PASS: " + checks + " checks; 90 formats, continuity, levels, 72-hour phase and device invalidation");
        var health = new EchoAwake.RenderHealth();
        health.Observe(0, 0, 970); health.Observe(10, 529, 970); health.Observe(35, 0, 970);
        Assert(health.Underruns == 1 && health.MaxWakeGap == 25 && health.MaxPadding == 529, "render health tracks starvation and wake gaps");
        bool invalidPadding = false;
        try { health.Observe(45, 971, 970); } catch (System.IO.IOException) { invalidPadding = true; }
        Assert(invalidPadding, "invalid queue size is rejected");
        int retries = 0;
        Assert(EchoAwake.RecoveryDelay(true, 1, ref retries) == 250 && EchoAwake.RecoveryDelay(true, 1, ref retries) == 250, "transient audio errors retry promptly");
        Assert(EchoAwake.RecoveryDelay(true, 1, ref retries) == 10000, "persistent audio errors back off");
        Assert(EchoAwake.RecoveryDelay(true, 60000, ref retries) == 250, "stable playback restores quick recovery budget");
        Assert(EchoAwake.RecoveryDelay(false, 1, ref retries) == 10000, "absent device is polled slowly");
        SetupTests.Run(args.Length == 0 ? null : args[0]);
        return 0;
    }
}
