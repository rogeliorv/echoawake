using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

static class BluetoothResync
{
    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }
    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector connector);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector connector);
        [PreserveSig] int GetConnectorIdConnectedTo(out IntPtr id);
        [PreserveSig] int GetDeviceIdConnectedTo(out IntPtr id);
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Property { internal Guid Set; internal uint Id, Flags; }
    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IKsControl
    {
        [PreserveSig] int KsProperty(ref Property property, uint propertySize, IntPtr data, uint dataSize, out uint returned);
    }
    static Property Request(uint id, uint flags)
    { return new Property { Set = new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D"), Id = id, Flags = flags }; }
    static void Check(int result) { if (result == unchecked((int)0x80004002) || result == unchecked((int)0x80004001)) throw new NotSupportedException("Audio driver control is unavailable."); Marshal.ThrowExceptionForHR(result); }
    static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }
    static IKsControl Open(string endpointId, out string adapterId)
    {
        adapterId = null; ITopology topology = null; IConnector connector = null; IntPtr id = IntPtr.Zero;
        try
        {
            topology = (ITopology)EchoAwake.ActivateDevice(endpointId, typeof(ITopology).GUID);
            uint count; Check(topology.GetConnectorCount(out count));
            if (count == 0) throw new NotSupportedException("The selected endpoint has no audio-adapter connector.");
            Check(topology.GetConnector(0, out connector)); Check(connector.GetDeviceIdConnectedTo(out id));
            adapterId = Marshal.PtrToStringUni(id); return (IKsControl)EchoAwake.ActivateDevice(adapterId, typeof(IKsControl).GUID);
        }
        catch (InvalidCastException error) { throw new NotSupportedException("Audio driver control is unavailable.", error); }
        catch (NotImplementedException error) { throw new NotSupportedException("Audio driver control is unavailable.", error); }
        finally { if (id != IntPtr.Zero) Marshal.FreeCoTaskMem(id); Release(connector); Release(topology); }
    }
    static bool Supports(IKsControl control, uint id)
    {
        IntPtr data = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(data, 0); var property = Request(id, 0x200); uint returned;
            int result = control.KsProperty(ref property, 24, data, 4, out returned);
            return result >= 0 && returned >= 4 && (Marshal.ReadInt32(data) & 1) != 0;
        }
        finally { Marshal.FreeHGlobal(data); }
    }
    internal static bool Supported(string id)
    {
        IKsControl control = null;
        string adapterId; try { control = Open(id, out adapterId); return Supports(control, 0) && Supports(control, 1); }
        finally { Release(control); }
    }
    static void Send(IKsControl control, uint id)
    { var property = Request(id, 1); uint returned; Check(control.KsProperty(ref property, 24, IntPtr.Zero, 0, out returned)); }
    static bool WaitState(string id, bool active, int milliseconds)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            try { if (((EchoAwake.DeviceState(id) & 1) != 0) == active) return true; }
            catch (COMException error) { if (!active && error.ErrorCode == unchecked((int)0x80070490)) return true; }
            Thread.Sleep(100);
        } while (elapsed.ElapsedMilliseconds < milliseconds);
        return false;
    }
    internal static void Reset(string id)
    {
        IKsControl control = null;
        try
        {
            string adapterId; control = Open(id, out adapterId);
            if (!Supports(control, 0) || !Supports(control, 1)) throw new NotSupportedException("This driver does not support a targeted Bluetooth audio reconnect.");
            Perform(() => Send(control, 1), () => WaitState(id, false, 5000), () => {
                try { Send(control, 0); }
                catch (Exception error)
                {
                    if (!(error is COMException || error is UnauthorizedAccessException)) throw;
                    Release(control); control = null; control = (IKsControl)EchoAwake.ActivateDevice(adapterId, typeof(IKsControl).GUID); Send(control, 0);
                }
            }, () => WaitState(id, true, 15000), () => Thread.Sleep(1000));
        }
        finally { Release(control); }
    }

    internal static void Perform(Action disconnect, Func<bool> waitDisconnected, Action reconnect, Func<bool> waitConnected, Action settle)
    {
        bool disconnected = false;
        try { disconnect(); disconnected = waitDisconnected(); settle(); }
        finally { reconnect(); }
        if (!waitConnected()) throw new TimeoutException("The selected Bluetooth audio output did not reconnect.");
        if (!disconnected) throw new InvalidOperationException("The driver accepted the reset but no disconnect transition was observed.");
    }
}
