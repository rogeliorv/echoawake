using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

static class UserStorage
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    internal static string MaintenanceDirectory(string directory = null)
    {
        string path = Path.GetFullPath(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EchoAwake-Maintenance"));
        SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
        var security = new DirectorySecurity();
        security.SetOwner(user); security.SetAccessRuleProtection(true, false);
        foreach (SecurityIdentifier identity in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(identity, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The EchoAwake maintenance folder must not be a filesystem link.");
        Directory.CreateDirectory(path, security);
        if (!user.Equals(Directory.GetAccessControl(path, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("The EchoAwake maintenance folder is owned by a different account.");
        Directory.SetAccessControl(path, security);
        return path;
    }

    sealed class SetupLease : IDisposable
    {
        internal FileStream File;
        internal Mutex Legacy;
        public void Dispose() { if (Legacy != null) Legacy.Dispose(); File.Dispose(); }
    }

    static Mutex GuardLegacySetup(string legacyName)
    {
        SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
        var security = new MutexSecurity(); security.SetOwner(user); security.SetAccessRuleProtection(true, false);
        foreach (SecurityIdentifier identity in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new MutexAccessRule(identity, MutexRights.FullControl, AccessControlType.Allow));
        try
        {
            bool created;
            var mutex = new Mutex(false, legacyName ?? @"Global\EchoAwake.Setup." + user.Value, out created, security);
            if (created) return mutex;
            bool trusted;
            try
            {
                IdentityReference owner = mutex.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                trusted = user.Equals(owner) || new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Equals(owner) ||
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Equals(owner);
            }
            finally { mutex.Dispose(); }
            if (trusted) throw new IOException("Another EchoAwake setup window is open. Close it and retry.");
        }
        catch (UnauthorizedAccessException) { }
        catch (WaitHandleCannotBeOpenedException) { }
        return null;
    }

    internal static IDisposable AcquireSetupLock(string directory = null, string legacyName = null)
    {
        string path = Path.Combine(MaintenanceDirectory(directory), "setup.lock");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The setup lock must not be a filesystem link.");
        FileStream file;
        try { file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("Another EchoAwake setup window may be open. Close it and retry.", error); }
        try { return new SetupLease { File = file, Legacy = GuardLegacySetup(legacyName) }; }
        catch { file.Dispose(); throw; }
    }

    internal static IDisposable AcquireAudioLease(string executable)
    {
        string name;
        using (var hash = System.Security.Cryptography.SHA256.Create())
            name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(executable).ToUpperInvariant()))).Replace("-", "");
        string path = Path.Combine(UserStorage.MaintenanceDirectory(), "audio-" + name + ".lock");
        var age = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { if (age.ElapsedMilliseconds >= 35000) throw; System.Threading.Thread.Sleep(100); }
        }
    }
    internal static void AppendLog(string path, string message)
    {
        using (SafeFileHandle handle = CreateFile(path, 0x40000080, 1, IntPtr.Zero, 4, 0x200080, IntPtr.Zero))
        {
            if (handle.IsInvalid) throw new IOException("Could not open the EchoAwake log.", new Win32Exception(Marshal.GetLastWin32Error()));
            FileInformation info;
            if (!GetFileInformationByHandle(handle, out info)) throw new IOException("Could not validate the EchoAwake log.");
            if (info.Links != 1 || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
                throw new IOException("EchoAwake will not append to a linked log file.");
            using (var stream = new FileStream(handle, FileAccess.Write))
            {
                stream.Seek(0, SeekOrigin.End);
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.WriteLine(message);
            }
        }
    }
}
