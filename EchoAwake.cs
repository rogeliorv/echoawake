using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

// Built with the C# 5 compiler included in Windows; no external runtime or audio libraries.
static class EchoAwake
{
    const uint EventCallback = 0x40000, NoPersist = 0x80000;
    static string logPath;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId(out IntPtr id);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid format; public uint id; }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyValue
    {
        public ushort type, reserved1, reserved2, reserved3;
        public IntPtr pointer, unused;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long periodicity, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropertyValue value);

    static void Check(int result) { Marshal.ThrowExceptionForHR(result); }
    static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }

    static readonly Queue<string> logQueue = new Queue<string>();
    static bool logging;
    static void Log(string message)
    {
        if (logPath == null) return;
        lock (logQueue)
        {
            if (logQueue.Count >= 32) return;
            logQueue.Enqueue(DateTime.Now.ToString("s") + " " + message);
            if (logging) return;
            logging = true;
            ThreadPool.QueueUserWorkItem(state => {
                while (true)
                {
                    string entry;
                    lock (logQueue)
                    {
                        if (logQueue.Count == 0) { logging = false; return; }
                        entry = logQueue.Dequeue();
                    }
                    try { UserStorage.AppendLog(logPath, entry); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            });
        }
    }

    sealed class AudioScheduling : IDisposable
    {
        [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr AvSetMmThreadCharacteristics(string taskName, out uint taskIndex);
        [DllImport("avrt.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
        readonly IntPtr handle;
        internal AudioScheduling()
        {
            uint index; handle = AvSetMmThreadCharacteristics("Audio", out index);
            Log(handle == IntPtr.Zero ? "MMCSS Audio unavailable; using normal scheduling" : "MMCSS Audio enabled");
        }
        public void Dispose() { if (handle != IntPtr.Zero) AvRevertMmThreadCharacteristics(handle); }
    }

    internal sealed class RenderHealth
    {
        internal long Underruns, MaxWakeGap;
        internal uint MaxPadding;
        long previous = -1;
        internal void Observe(long milliseconds, uint padding, uint capacity)
        {
            if (padding > capacity) throw new IOException("Invalid audio buffer padding");
            if (previous >= 0)
            {
                MaxWakeGap = Math.Max(MaxWakeGap, milliseconds - previous);
                if (padding == 0) Underruns++;
            }
            previous = milliseconds; MaxPadding = Math.Max(MaxPadding, padding);
        }
    }
    static string FriendlyName(IDevice device)
    {
        IPropertyStore store = null;
        var value = new PropertyValue();
        try
        {
            Check(device.OpenPropertyStore(0, out store));
            var key = new PropertyKey { format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), id = 14 };
            Check(store.GetValue(ref key, out value));
            return value.type == 31 ? Marshal.PtrToStringUni(value.pointer) ?? "" : "";
        }
        finally { PropVariantClear(ref value); Release(store); }
    }

    internal sealed class AudioOutput
    {
        internal string Name, Id;
        internal bool Offline { get; set; }
        public override string ToString() { return Name + (Offline ? " (not connected)" : ""); }
    }

    internal static AudioOutput[] Outputs()
    {
        IDeviceEnumerator enumerator = null;
        IDeviceCollection devices = null;
        var outputs = new List<AudioOutput>();
        try
        {
            enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            Check(enumerator.EnumAudioEndpoints(0, 1, out devices));
            uint count;
            Check(devices.GetCount(out count));
            for (uint i = 0; i < count; i++)
            {
                IDevice device = null;
                try
                {
                    Check(devices.Item(i, out device));
                    string name = FriendlyName(device);
                    if (name.IndexOf("Hands", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        IntPtr id;
                        Check(device.GetId(out id));
                        try { outputs.Add(new AudioOutput { Name = name, Id = Marshal.PtrToStringUni(id) }); }
                        finally { Marshal.FreeCoTaskMem(id); }
                    }
                }
                catch (Exception error)
                {
                    if (!(error is ExternalException || error is UnauthorizedAccessException || error is ArgumentException)) throw;
                    Log("skipping unavailable output: " + error.Message);
                }
                finally { Release(device); }
            }
            return outputs.ToArray();
        }
        finally { Release(devices); Release(enumerator); }
    }

    internal static int SelectOutput(AudioOutput[] outputs, AudioOutput desired)
    {
        for (int i = 0; i < outputs.Length; i++)
            if (!String.IsNullOrEmpty(desired.Id) && String.Equals(outputs[i].Id, desired.Id, StringComparison.Ordinal)) return i;
        if (!String.IsNullOrEmpty(desired.Id)) return -1;
        for (int i = 0; i < outputs.Length; i++)
            if (String.Equals(outputs[i].Name, desired.Name, StringComparison.OrdinalIgnoreCase)) return i;
        for (int i = 0; i < outputs.Length; i++)
            if (outputs[i].Name.IndexOf(desired.Name, StringComparison.OrdinalIgnoreCase) >= 0) return i;
        return -1;
    }

    internal static string OptionalText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static AudioOutput ReadSelection(string directory, string fallback = "(Echo")
    {
        string name = OptionalText(Path.Combine(directory, "device.txt"));
        name = name == null ? fallback : name.Trim();
        if (String.IsNullOrWhiteSpace(name)) throw new InvalidDataException("The saved audio output is empty. Open EchoAwake Setup to choose an output.");
        var result = new AudioOutput { Name = name };
        string endpoint = OptionalText(Path.Combine(directory, "endpoint.txt"));
        if (endpoint != null)
        {
            string[] parts = endpoint.Split(new[] { '\n' }, 2);
            if (parts.Length != 2 || String.IsNullOrWhiteSpace(parts[0])) throw new InvalidDataException("The saved output identity is invalid. Open EchoAwake Setup to choose an output.");
            if (parts[1].Trim() == name) result.Id = parts[0].Trim();
        }
        return result;
    }

    internal static AudioOutput ResolveSelection(string directory, string explicitName)
    {
        return explicitName == null ? ReadSelection(directory) : new AudioOutput { Name = explicitName };
    }

    static IDevice SelectDevice(AudioOutput desired, bool list, out string selectedName)
    {
        AudioOutput[] outputs = Outputs();
        int selected = SelectOutput(outputs, desired);
        selectedName = selected < 0 ? desired.Name : outputs[selected].Name;
        if (list)
            for (int i = 0; i < outputs.Length; i++) Console.WriteLine((i == selected ? "* " : "  ") + i + "  " + outputs[i].Name);
        if (selected < 0) return null;
        IDeviceEnumerator enumerator = (IDeviceEnumerator)new DeviceEnumerator();
        try
        {
            IDevice device;
            Check(enumerator.GetDevice(outputs[selected].Id, out device));
            return device;
        }
        finally { Release(enumerator); }
    }

    internal sealed class SignalFormat
    {
        internal int Rate, Channels, Bits, BlockAlign;
        internal bool Float;
        byte[] positive, negative;

        internal static SignalFormat Read(IntPtr format)
        {
            int tag = (ushort)Marshal.ReadInt16(format, 0);
            var result = new SignalFormat {
                Channels = (ushort)Marshal.ReadInt16(format, 2), Rate = Marshal.ReadInt32(format, 4),
                BlockAlign = (ushort)Marshal.ReadInt16(format, 12), Bits = (ushort)Marshal.ReadInt16(format, 14)
            };
            if (tag == 0xfffe && (ushort)Marshal.ReadInt16(format, 16) >= 22)
            {
                Guid subtype = (Guid)Marshal.PtrToStructure(IntPtr.Add(format, 24), typeof(Guid));
                if (subtype == new Guid("00000001-0000-0010-8000-00AA00389B71")) tag = 1;
                else if (subtype == new Guid("00000003-0000-0010-8000-00AA00389B71")) tag = 3;
                int validBits = (ushort)Marshal.ReadInt16(format, 18);
                if (tag == 1 && (validBits < 16 || validBits > result.Bits))
                    throw new NotSupportedException("PCM precision cannot preserve the keepalive signal level");
            }
            result.Float = tag == 3;
            if (result.Rate < 50 || result.Channels < 1 || result.BlockAlign != result.Channels * (result.Bits / 8) ||
                !(tag == 1 && (result.Bits == 16 || result.Bits == 24 || result.Bits == 32) ||
                  tag == 3 && (result.Bits == 32 || result.Bits == 64)))
                throw new NotSupportedException("Unsupported endpoint mix format");
            if (result.Float)
            {
                result.positive = result.Bits == 32 ? BitConverter.GetBytes(1 / 32768.0f) : BitConverter.GetBytes(1 / 32768.0);
                result.negative = result.Bits == 32 ? BitConverter.GetBytes(-1 / 32768.0f) : BitConverter.GetBytes(-1 / 32768.0);
            }
            return result;
        }

        internal void Fill(byte[] data, int frames, long firstFrame)
        {
            Array.Clear(data, 0, checked(frames * BlockAlign));
            int period = Rate / 50, sampleBytes = Bits / 8;
            long firstPulse = (period - firstFrame % period) % period;
            for (long f = firstPulse; f < frames; f += period)
            {
                int sign = ((firstFrame + f) / period) % 2 == 0 ? 1 : -1;
                byte[] sample = sign > 0 ? positive : negative;
                int integer = sign * (1 << (Bits - 16));
                for (int channel = 0; channel < Channels; channel++)
                    for (int b = 0; b < sampleBytes; b++)
                        data[(int)f * BlockAlign + channel * sampleBytes + b] = Float ? sample[b] : (byte)(integer >> (8 * b));
            }
        }
    }

    static void Play(IDevice device)
    {
        IAudioClient client = null;
        IRenderClient render = null;
        IntPtr mixFormat = IntPtr.Zero;
        using (var scheduling = new AudioScheduling())
        using (var ready = new AutoResetEvent(false))
        {
            try
            {
                object service;
                Guid iid = typeof(IAudioClient).GUID;
                Check(device.Activate(ref iid, 23, IntPtr.Zero, out service));
                client = (IAudioClient)service;
                Check(client.GetMixFormat(out mixFormat));
                SignalFormat format = SignalFormat.Read(mixFormat);
                // Zero requests the smallest shared buffer supported by the endpoint's default period.
                Check(client.Initialize(0, EventCallback | NoPersist, 0, 0, mixFormat, IntPtr.Zero));
                Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
                uint capacity;
                Check(client.GetBufferSize(out capacity));
                iid = typeof(IRenderClient).GUID;
                Check(client.GetService(ref iid, out service));
                render = (IRenderClient)service;
                byte[] signal = new byte[checked((int)capacity * format.BlockAlign)];
                long frame = 0;
                Write(render, format, signal, capacity, ref frame);
                var age = Stopwatch.StartNew(); var health = new RenderHealth(); long nextReport = 60000;
                Check(client.Start());
                Log("WASAPI started: " + format.Rate + " Hz, " + format.Channels + " channels, " +
                    format.Bits + "-bit " + (format.Float ? "float" : "PCM") + ", buffer " +
                    (1000.0 * capacity / format.Rate).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms");
                while (true)
                {
                    if (!ready.WaitOne(5000)) throw new IOException("Audio event stalled for 5 seconds");
                    uint padding;
                    Check(client.GetCurrentPadding(out padding));
                    health.Observe(age.ElapsedMilliseconds, padding, capacity);
                    uint available = capacity - padding;
                    if (available != 0) Write(render, format, signal, available, ref frame);
                    if (logPath != null && age.ElapsedMilliseconds >= nextReport)
                    {
                        nextReport = age.ElapsedMilliseconds + 60000;
                        Log("render health: elapsed " + age.ElapsedMilliseconds + " ms; max observed local padding " +
                            (1000.0 * health.MaxPadding / format.Rate).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) +
                            " ms; empty-buffer observations " + health.Underruns + "; max wake gap " + health.MaxWakeGap + " ms; Bluetooth delay unmeasured");
                    }
                }
            }
            finally
            {
                if (client != null) { client.Stop(); client.Reset(); }
                Release(render); Release(client);
                if (mixFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormat);
            }
        }
    }

    internal static void Write(IRenderClient render, SignalFormat format, byte[] signal, uint frames, ref long frame)
    {
        format.Fill(signal, (int)frames, frame);
        IntPtr destination;
        Check(render.GetBuffer(frames, out destination));
        try { Marshal.Copy(signal, 0, destination, checked((int)frames * format.BlockAlign)); }
        catch { render.ReleaseBuffer(frames, 2); throw; }
        Check(render.ReleaseBuffer(frames, 0));
        frame += frames;
    }

    internal static int RecoveryDelay(bool attempted, long uptime, ref int quickRetries)
    {
        if (uptime >= 60000) quickRetries = 0;
        if (attempted && quickRetries < 2) { quickRetries++; return 250; }
        return 10000;
    }
    [MTAThread]
    static int Main(string[] args)
    {
        string match = null;
        bool list = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--device" && i + 1 < args.Length) match = args[++i];
            else if (args[i] == "--list") list = true;
            else if (args[i] == "--log") logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EchoAwake.log");
            else { Console.Error.WriteLine("usage: EchoAwake [--device <text>] [--log] [--list]"); return 2; }
        }
        if (match != null && String.IsNullOrWhiteSpace(match)) { Console.Error.WriteLine("--device needs a nonempty output name."); return 2; }
        if (list)
        {
            try
            {
                AudioOutput desired = ResolveSelection(AppDomain.CurrentDomain.BaseDirectory, match);
                string name;
                IDevice device = SelectDevice(desired, true, out name);
                bool found = device != null;
                Release(device);
                if (!found) Console.WriteLine("No output device matches \"" + name + "\". Use --device <part of the name>.");
                return found ? 0 : 1;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ExternalException)) throw;
                Console.Error.WriteLine("Cannot list audio outputs: " + error.Message); return 1;
            }
        }
        bool created;
        using (new Mutex(true, @"Local\EchoAwake", out created))
        {
            if (!created) return 0;
            int quickRetries = 0;
            while (true)
            {
                IDevice device = null; bool attempted = false; var uptime = Stopwatch.StartNew();
                try
                {
                    string name;
                    AudioOutput desired = ResolveSelection(AppDomain.CurrentDomain.BaseDirectory, match);
                    device = SelectDevice(desired, false, out name);
                    if (device != null) { attempted = true; Log("playing on " + name); Play(device); }
                }
                catch (Exception error)
                {
                    if (!(error is ExternalException || error is IOException || error is InvalidDataException || error is NotSupportedException || error is UnauthorizedAccessException)) throw;
                    Log("audio recovery: " + error.Message + " (0x" + error.HResult.ToString("X8") + ")");
                }
                finally { Release(device); }
                Thread.Sleep(RecoveryDelay(attempted, uptime.ElapsedMilliseconds, ref quickRetries));
            }
        }
    }
}
