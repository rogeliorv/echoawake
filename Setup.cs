using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class Registration
{
    internal string Startup;
    internal Dictionary<string, object> Uninstall = new Dictionary<string, object>();
    internal byte[] Shortcut;
}

interface IInstallationHost
{
    Registration Capture();
    void Register(string root, bool startup);
    void Restore(Registration registration);
    void Unregister();
    bool Stop(string executable, Action stopped = null);
    void Start(string executable, string arguments);
}

sealed class Installation
{
    internal readonly string Root;
    readonly IInstallationHost host;
    readonly string maintenanceDirectory;
    internal Installation(string root, IInstallationHost host, string maintenanceDirectory = null)
    {
        Root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        this.host = host;
        this.maintenanceDirectory = maintenanceDirectory;
    }

    internal static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char character in value)
        {
            if (character == '\\') { slashes++; continue; }
            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    internal string Device
    {
        get
        {
            string path = Path.Combine(Root, "device.txt");
            string saved = EchoAwake.OptionalText(path);
            if (saved != null) return saved.Trim();
            string startup = host.Capture().Startup;
            if (!String.IsNullOrEmpty(startup))
            {
                string[] arguments = SplitCommandLine(startup);
                for (int i = 1; i + 1 < arguments.Length; i++)
                    if (arguments[i] == "--device") return arguments[i + 1];
            }
            return "(Echo";
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
    internal static string[] SplitCommandLine(string commandLine)
    {
        int count;
        IntPtr pointer = CommandLineToArgvW(commandLine, out count);
        if (pointer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var arguments = new string[count];
            for (int i = 0; i < count; i++) arguments[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size));
            return arguments;
        }
        finally { LocalFree(pointer); }
    }

    static void WriteStaged(string path, byte[] bytes)
    {
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
    }

    internal static void Promote(string staged, string target)
    {
        if (File.Exists(target)) File.Replace(staged, target, null);
        else File.Move(staged, target);
    }

    static string PreviousArguments(string executable, Registration previous)
    {
        string prefix = Quote(executable);
        return previous.Startup != null && previous.Startup.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? previous.Startup.Substring(prefix.Length).Trim() : "--log";
    }

    static string UniqueName() { return DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"); }

    internal void Install(byte[] application, byte[] maintenance, string device, bool startup, string endpointId = null, int? resyncMinutes = null)
    {
        if (String.IsNullOrWhiteSpace(device) || device.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException("Choose an audio output, or enter part of its name.");
        if (endpointId != null && (String.IsNullOrWhiteSpace(endpointId) || endpointId.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0))
            throw new ArgumentException("The selected audio output is invalid. Click Refresh and select it again.");
        Registration previous = host.Capture();
        if (resyncMinutes.HasValue && (resyncMinutes.Value < 0 || resyncMinutes.Value > 1440)) throw new ArgumentOutOfRangeException("resyncMinutes");
        if (resyncMinutes.GetValueOrDefault() > 0)
        {
            var outputs = EchoAwake.Outputs(); int index = EchoAwake.SelectOutput(outputs, new EchoAwake.AudioOutput { Name = device, Id = endpointId });
            if (index >= 0 && !BluetoothResync.Supported(outputs[index].Id)) throw new NotSupportedException("The selected output does not support a targeted Bluetooth reconnect.");
        }
        string transaction = Path.Combine(Root, "archive", UniqueName());
        Directory.CreateDirectory(transaction);
        string[] names = { "EchoAwake.exe", "EchoAwake-Setup.exe", "device.txt", "endpoint.txt", "resync-minutes.txt" };
        var existed = new HashSet<string>();
        foreach (string name in names)
        {
            string path = Path.Combine(Root, name);
            if (File.Exists(path)) { File.Copy(path, Path.Combine(transaction, name)); existed.Add(name); }
        }
        string executable = Path.Combine(Root, names[0]);
        string setup = Path.Combine(Root, names[1]);
        WriteStaged(Path.Combine(transaction, "new-app"), application);
        WriteStaged(Path.Combine(transaction, "new-setup"), maintenance);
        WriteStaged(Path.Combine(transaction, "new-device"), new UTF8Encoding(false).GetBytes(device.Trim()));
        if (endpointId != null) WriteStaged(Path.Combine(transaction, "new-endpoint"), new UTF8Encoding(false).GetBytes(endpointId + "\n" + device.Trim()));
        if (resyncMinutes.HasValue) WriteStaged(Path.Combine(transaction, "new-resync"), Encoding.ASCII.GetBytes(resyncMinutes.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        bool stopped = false;
        try
        {
            stopped = host.Stop(executable, () => stopped = true);
            Promote(Path.Combine(transaction, "new-app"), executable);
            // An installed maintenance window can reinstall its own version without rewriting its loaded image.
            if (!SameBytes(setup, maintenance)) Promote(Path.Combine(transaction, "new-setup"), setup);
            Promote(Path.Combine(transaction, "new-device"), Path.Combine(Root, "device.txt"));
            string endpointPath = Path.Combine(Root, "endpoint.txt");
            if (endpointId != null) Promote(Path.Combine(transaction, "new-endpoint"), endpointPath);
            else if (File.Exists(endpointPath)) File.Move(endpointPath, Path.Combine(transaction, "unused-endpoint"));
            if (resyncMinutes.HasValue) Promote(Path.Combine(transaction, "new-resync"), Path.Combine(Root, "resync-minutes.txt"));
            host.Register(Root, startup);
            host.Start(executable, "--log");
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            Action<Action> attempt = action => { try { action(); } catch (Exception error) { errors.Add(error); } };
            attempt(() => host.Stop(executable));
            foreach (string name in names)
            {
                string capturedName = name;
                attempt(() =>
                {
                    string path = Path.Combine(Root, capturedName);
                    if (existed.Contains(capturedName))
                    {
                        byte[] backup = File.ReadAllBytes(Path.Combine(transaction, capturedName));
                        if (!SameBytes(path, backup))
                        {
                            string staged = Path.Combine(transaction, "restore-" + capturedName);
                            WriteStaged(staged, backup); Promote(staged, path);
                        }
                    }
                    else if (File.Exists(path)) File.Move(path, Path.Combine(transaction, "failed-" + capturedName));
                });
            }
            attempt(() => host.Restore(previous));
            if (stopped)
                attempt(() =>
                {
                    host.Start(executable, PreviousArguments(executable, previous));
                });
            if (errors.Count != 0)
            {
                errors.Insert(0, failure);
                throw new IOException("Installation failed and could not fully restore the previous version. Backups: " + transaction, new AggregateException(errors));
            }
            throw new IOException("Installation failed. The previous installation was restored. Backups: " + transaction, failure);
        }
    }

    internal string Uninstall()
    {
        Environment.CurrentDirectory = UserStorage.MaintenanceDirectory(maintenanceDirectory);
        Registration previous = host.Capture();
        string archive = Path.Combine(Path.GetDirectoryName(Root), "EchoAwake-Archive", UniqueName());
        bool stopped = false;
        bool moved = false;
        try
        {
            stopped = host.Stop(Path.Combine(Root, "EchoAwake.exe"), () => stopped = true);
            if (Directory.Exists(Root))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(archive));
                Directory.Move(Root, archive); moved = true;
            }
            host.Unregister();
            return moved ? archive : null;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            Action<Action> attempt = action => { try { action(); } catch (Exception error) { errors.Add(error); } };
            if (moved) attempt(() => Directory.Move(archive, Root));
            attempt(() => host.Restore(previous));
            if (stopped) attempt(() => host.Start(Path.Combine(Root, "EchoAwake.exe"), PreviousArguments(Path.Combine(Root, "EchoAwake.exe"), previous)));
            if (errors.Count != 0)
            {
                errors.Insert(0, failure);
                throw new IOException("Uninstall failed and could not fully restore the previous installation.", new AggregateException(errors));
            }
            throw new IOException("Uninstall failed. The previous installation was restored.", failure);
        }
    }

    internal static bool SameBytes(string path, byte[] bytes)
    {
        if (!File.Exists(path)) return false;
        byte[] existing = File.ReadAllBytes(path);
        if (existing.Length != bytes.Length) return false;
        for (int i = 0; i < bytes.Length; i++) if (existing[i] != bytes[i]) return false;
        return true;
    }

    internal static void ReplaceBytes(string path, byte[] bytes)
    {
        string staged = path + ".restore-" + Guid.NewGuid().ToString("N");
        WriteStaged(staged, bytes); Promote(staged, path);
    }
}

sealed class WindowsInstallationHost : IInstallationHost
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string uninstallKey, runValue, shortcut, maintenanceDirectory, shortcutArchive;

    internal WindowsInstallationHost(string suffix = "", string shortcutPath = null, string maintenanceDirectory = null)
    {
        runValue = "EchoAwake" + suffix;
        uninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + runValue;
        shortcut = shortcutPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "EchoAwake.lnk");
        this.maintenanceDirectory = maintenanceDirectory;
        shortcutArchive = maintenanceDirectory == null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EchoAwake-Archive") :
            Path.Combine(maintenanceDirectory, "shortcut-archive");
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    public Registration Capture()
    {
        var result = new Registration();
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            if (key != null) result.Startup = key.GetValue(runValue) as string;
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(uninstallKey))
            if (key != null) foreach (string name in key.GetValueNames()) result.Uninstall[name] = key.GetValue(name);
        if (File.Exists(shortcut)) result.Shortcut = File.ReadAllBytes(shortcut);
        return result;
    }

    public void Register(string root, bool startup)
    {
        string executable = Path.Combine(root, "EchoAwake.exe");
        string maintenance = Path.Combine(root, "EchoAwake-Setup.exe");
        string command = Installation.Quote(executable) + " --log";
        if (startup && command.Length > 260) throw new IOException("The Windows sign-in command is too long. Disable start at sign-in and try again.");
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (startup) key.SetValue(runValue, command);
            else key.DeleteValue(runValue, false);
        }
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(uninstallKey))
        {
            key.SetValue("DisplayName", "EchoAwake"); key.SetValue("DisplayVersion", ReleaseInfo.Version);
            key.SetValue("Publisher", "rogeliorv"); key.SetValue("InstallLocation", root);
            key.SetValue("DisplayIcon", maintenance); key.SetValue("URLInfoAbout", ReleaseInfo.Repository);
            key.SetValue("UninstallString", Installation.Quote(maintenance) + " --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord); key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        object shell = null, link = null;
        string stagedShortcut = shortcut + ".stage-" + Guid.NewGuid().ToString("N") + ".lnk";
        try
        {
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { stagedShortcut });
                Type type = link.GetType();
                type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { maintenance });
                type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { UserStorage.MaintenanceDirectory(maintenanceDirectory) });
                type.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Manage or uninstall EchoAwake" });
                type.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally { if (link != null) Marshal.ReleaseComObject(link); if (shell != null) Marshal.ReleaseComObject(shell); }
            Installation.Promote(stagedShortcut, shortcut);
        }
        finally { if (File.Exists(stagedShortcut)) File.Move(stagedShortcut, stagedShortcut + ".pending"); }
    }

    void ArchiveShortcut()
    {
        if (File.Exists(shortcut))
        {
            Directory.CreateDirectory(shortcutArchive);
            File.Move(shortcut, Path.Combine(shortcutArchive, Guid.NewGuid().ToString("N") + ".lnk"));
        }
    }

    public void Restore(Registration registration)
    {
        var errors = new List<Exception>();
        Action<Action> attempt = action => { try { action(); } catch (Exception error) { errors.Add(error); } };
        attempt(() => {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (registration.Startup != null) key.SetValue(runValue, registration.Startup);
                else key.DeleteValue(runValue, false);
            }
        });
        attempt(() => {
            if (registration.Uninstall.Count == 0) Registry.CurrentUser.DeleteSubKeyTree(uninstallKey, false);
            else using (RegistryKey key = Registry.CurrentUser.CreateSubKey(uninstallKey))
            {
                foreach (string name in key.GetValueNames()) if (!registration.Uninstall.ContainsKey(name)) key.DeleteValue(name);
                foreach (var pair in registration.Uninstall) key.SetValue(pair.Key, pair.Value);
            }
        });
        attempt(() => {
            if (registration.Shortcut == null) ArchiveShortcut();
            else if (!Installation.SameBytes(shortcut, registration.Shortcut)) Installation.ReplaceBytes(shortcut, registration.Shortcut);
        });
        if (errors.Count != 0) throw new AggregateException("Some Windows entries could not be restored.", errors);
    }

    public void Unregister()
    {
        ArchiveShortcut();
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (key != null) key.DeleteValue(runValue, false);
        Registry.CurrentUser.DeleteSubKeyTree(uninstallKey, false);
    }

    public bool Stop(string executable, Action onStopped = null)
    {
        using (ResyncControl.AudioLease(executable)) return StopCore(executable, onStopped);
    }
    bool StopCore(string executable, Action onStopped)
    {
        bool stopped = false;
        foreach (Process process in Process.GetProcessesByName("EchoAwake"))
            using (process)
            {
                IntPtr handle = OpenProcess(0x101001, false, process.Id);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    var path = new StringBuilder(32768); int length = path.Capacity;
                    if (!QueryFullProcessImageName(handle, 0, path, ref length) ||
                        !String.Equals(Path.GetFullPath(path.ToString()), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase)) continue;
                    if (WaitForSingleObject(handle, 0) == 0) continue;
                    if (!TerminateProcess(handle, 0) && WaitForSingleObject(handle, 0) != 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (WaitForSingleObject(handle, 10000) != 0) throw new IOException("EchoAwake could not be stopped. Close it and retry.");
                    stopped = true;
                    if (onStopped != null) onStopped();
                }
                finally { CloseHandle(handle); }
            }
        return stopped;
    }

    public void Start(string executable, string arguments)
    {
        using (Process process = Process.Start(new ProcessStartInfo(executable, arguments) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)
        }))
            if (process.WaitForExit(750)) throw new IOException("EchoAwake exited before starting. Close any other copy and retry.");
    }
}

class SetupWindow : Form
{
    readonly Installation installation;
    readonly IInstallationHost host;
    readonly ComboBox output = new ComboBox();
    readonly CheckBox startup = new CheckBox();
    readonly Label status = new Label();
    readonly Button install = new Button(), uninstall = new Button();
    readonly CheckBox automaticResync = new CheckBox();
    readonly NumericUpDown resyncInterval = new NumericUpDown();
    readonly Button resyncNow = new Button();
    bool bindEndpoint, chooseDefault;

    internal EchoAwake.AudioOutput ChosenOutput
    {
        get { return bindEndpoint && output.SelectedItem is EchoAwake.AudioOutput ? (EchoAwake.AudioOutput)output.SelectedItem : new EchoAwake.AudioOutput { Name = output.Text }; }
    }

    internal SetupWindow(Installation installation, IInstallationHost host, string initialDevice = null, bool forUninstall = false)
    {
        this.installation = installation; this.host = host;
        Text = "EchoAwake Setup"; Font = new Font("Segoe UI", 10);
        ClientSize = new Size(560, 525); FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.Dpi;
        var title = new Label { Text = "Keep your Echo ready to play", Font = new Font(Font.FontFamily, 17, FontStyle.Bold),
            Location = new Point(24, 23), Size = new Size(512, 38) };
        Controls.Add(title);
        Controls.Add(new Label { Text = "Prevent repeated \"Playing from\" announcements after silence.\r\nInstalls for your Windows account. No administrator access needed.",
            Location = new Point(26, 74), Size = new Size(508, 52) });
        Controls.Add(new Label { Text = "Audio output", Location = new Point(26, 140), AutoSize = true });
        output.Location = new Point(26, 166); output.Size = new Size(406, 28); output.DropDownStyle = ComboBoxStyle.DropDown;
        output.SelectionChangeCommitted += (sender, args) => { bindEndpoint = true; chooseDefault = false; };
        output.TextUpdate += (sender, args) => { bindEndpoint = false; chooseDefault = false; };
        Controls.Add(output);
        var refresh = new Button { Text = "Refresh", Location = new Point(444, 164), Size = new Size(90, 31) };
        refresh.Click += (sender, args) => RefreshOutputs(); Controls.Add(refresh);
        startup.Text = "Start EchoAwake when I sign in"; startup.Location = new Point(26, 211); startup.Size = new Size(508, 28);
        startup.Checked = !File.Exists(Path.Combine(installation.Root, "EchoAwake.exe")) || host.Capture().Startup != null;
        Controls.Add(startup);
        automaticResync.Text = "Reconnect Bluetooth audio every"; automaticResync.Location = new Point(26, 249); automaticResync.Size = new Size(330, 28);
        resyncInterval.Location = new Point(366, 249); resyncInterval.Size = new Size(82, 28); resyncInterval.Minimum = 1; resyncInterval.Maximum = 1440; resyncInterval.Value = 30;
        int savedMinutes = 0;
        if (!forUninstall)
            try { savedMinutes = ResyncControl.ReadMinutes(installation.Root); }
            catch (Exception error) { if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)) throw; }
        automaticResync.Checked = savedMinutes > 0; if (savedMinutes > 0) resyncInterval.Value = savedMinutes;
        resyncInterval.Enabled = automaticResync.Checked;
        automaticResync.CheckedChanged += (sender, args) => resyncInterval.Enabled = automaticResync.Checked;
        Controls.Add(automaticResync); Controls.Add(resyncInterval);
        Controls.Add(new Label { Text = "minutes", Location = new Point(460, 254), AutoSize = true });
        Controls.Add(new Label { Text = "Optional resync briefly interrupts the selected Bluetooth audio output.\r\nAlexa may announce the reconnect. Other Bluetooth devices stay connected.", Location = new Point(26, 286), Size = new Size(508, 45) });
        Controls.Add(new Label { Text = "EchoAwake runs quietly in the background. Keeping audio active can\r\nprevent automatic sleep; you can still put the PC to sleep yourself.",
            Location = new Point(26, 341), Size = new Size(508, 45) });
        status.Location = new Point(26, 397); status.Size = new Size(508, 43); Controls.Add(status);
        install.Text = File.Exists(Path.Combine(installation.Root, "EchoAwake.exe")) ? "Update / apply" : "Install";
        install.Location = new Point(376, 462); install.Size = new Size(158, 38); install.Click += InstallClicked; Controls.Add(install);
        uninstall.Text = "Uninstall..."; uninstall.Location = new Point(26, 462); uninstall.Size = new Size(118, 38);
        uninstall.Enabled = Directory.Exists(installation.Root); uninstall.Click += (sender, args) => UninstallClicked(); Controls.Add(uninstall);
        resyncNow.Text = "Resync now"; resyncNow.Location = new Point(156, 462); resyncNow.Size = new Size(118, 38);
        resyncNow.Enabled = File.Exists(Path.Combine(installation.Root, "EchoAwake.exe"));
        resyncNow.Click += (sender, args) => RequestResync(); Controls.Add(resyncNow);
        var license = new LinkLabel { Text = "MIT license", Location = new Point(290, 473), AutoSize = true };
        license.LinkClicked += (sender, args) => MessageBox.Show(this, EchoAwakeSetup.ResourceText("License"), "EchoAwake license");
        Controls.Add(license); AcceptButton = install;
        chooseDefault = initialDevice == null && !File.Exists(Path.Combine(installation.Root, "EchoAwake.exe")) &&
            !File.Exists(Path.Combine(installation.Root, "device.txt"));
        if (initialDevice != null) output.Text = initialDevice;
        if (!forUninstall) RefreshOutputs();
        else { install.Enabled = false; output.Enabled = false; status.Text = "Review the items below before uninstalling."; }
    }

    void RefreshOutputs()
    {
        EchoAwake.AudioOutput desired;
        try
        {
            desired = bindEndpoint ? output.SelectedItem as EchoAwake.AudioOutput : null;
            if (desired == null) desired = !String.IsNullOrWhiteSpace(output.Text) ? new EchoAwake.AudioOutput { Name = output.Text } :
                EchoAwake.ReadSelection(installation.Root, installation.Device);
        }
        catch (InvalidDataException) { desired = new EchoAwake.AudioOutput { Name = "(Echo" }; chooseDefault = true; }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException)) throw;
            install.Enabled = false;
            status.Text = "Saved audio settings could not be read. You can still uninstall.\r\nClose any application locking them, then click Refresh.";
            return;
        }
        output.Items.Clear(); install.Enabled = true;
        try
        {
            EchoAwake.AudioOutput[] outputs = EchoAwake.Outputs(); output.Items.AddRange(outputs);
            int selected = EchoAwake.SelectOutput(outputs, desired);
            bindEndpoint = !String.IsNullOrEmpty(desired.Id);
            if (selected >= 0 && (bindEndpoint || chooseDefault))
            { output.SelectedItem = outputs[selected]; bindEndpoint = true; chooseDefault = false; }
            else if (bindEndpoint) { desired.Offline = true; output.Items.Add(desired); output.SelectedItem = desired; }
            else output.Text = desired.Name;
            status.Text = outputs.Length == 0 ? "Connect your Echo with Windows Bluetooth settings, then click Refresh.\r\nYou can also install now; EchoAwake will wait for it to connect." : "Choose your Echo, or enter part of its audio-output name.";
        }
        catch (Exception error)
        {
            bindEndpoint = !String.IsNullOrEmpty(desired.Id);
            if (bindEndpoint) { desired.Offline = true; output.Items.Add(desired); output.SelectedItem = desired; }
            else output.Text = desired.Name;
            status.Text = "Audio outputs unavailable. You can install now and connect later.\r\n" + error.Message;
        }
    }

    void InstallClicked(object sender, EventArgs args)
    {
        install.Enabled = false; uninstall.Enabled = false; UseWaitCursor = true;
        try
        {
            var selected = ChosenOutput;
            installation.Install(EchoAwakeSetup.ResourceBytes("Application"), File.ReadAllBytes(Application.ExecutablePath),
                selected.Name, startup.Checked, selected.Id, automaticResync.Checked ? (int)resyncInterval.Value : 0);
            chooseDefault = false;
            status.Text = "Installed and running. Open EchoAwake from Start to manage it.";
            install.Text = "Update / apply"; uninstall.Enabled = true; resyncNow.Enabled = true;
            MessageBox.Show(this, "EchoAwake is installed and running.\r\n\r\nYou can close this window. Open EchoAwake from Start to change settings or uninstall.",
                "EchoAwake", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error) { status.Text = "Installation was not completed."; MessageBox.Show(this, error.Message + "\r\n\r\n" + (error.InnerException == null ? "" : error.InnerException.Message), "EchoAwake setup", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { install.Enabled = true; UseWaitCursor = false; uninstall.Enabled = Directory.Exists(installation.Root); }
    }

    void RequestResync()
    {
        try
        {
            using (Process process = Process.Start(new ProcessStartInfo(Path.Combine(installation.Root, "EchoAwake.exe"), "--resync-now --log") {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = UserStorage.MaintenanceDirectory()
            }))
                if (process.WaitForExit(750) && process.ExitCode != 0) throw new IOException("Resync was not requested. Make sure the saved Echo output is connected and check EchoAwake.log.");
            status.Text = "Resync requested. Audio will briefly stop; Alexa may announce it.\r\nThe log records whether the reconnect was verified.";
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "EchoAwake resync", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    internal void UninstallClicked()
    {
        try { if (EchoAwakeSetup.RelaunchOutside(installation.Root, "--uninstall")) { Close(); return; } }
        catch (Exception error) { MessageBox.Show(this, "Uninstall could not start.\r\n\r\n" + error.Message, "EchoAwake setup", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        using (var confirmation = new Form { Text = "Uninstall EchoAwake", ClientSize = new Size(540, 295),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, Font = Font })
        {
            var table = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Location = new Point(18, 18), Size = new Size(504, 187) };
            table.Columns.Add("Item", 150); table.Columns.Add("What will happen", 330);
            table.Items.Add(new ListViewItem(new[] { "EchoAwake process", "Stop background playback" }));
            table.Items.Add(new ListViewItem(new[] { "Windows entries", "Remove sign-in, Start and uninstall entries" }));
            table.Items.Add(new ListViewItem(new[] { "Program files and logs", "Move to an archive; no files deleted" }));
            confirmation.Controls.Add(table);
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(278, 235), Size = new Size(112, 35) };
            var confirm = new Button { Text = "Uninstall", DialogResult = DialogResult.OK, Location = new Point(402, 235), Size = new Size(120, 35) };
            confirmation.Controls.Add(cancel); confirmation.Controls.Add(confirm); confirmation.CancelButton = cancel;
            if (confirmation.ShowDialog(this) != DialogResult.OK) return;
        }
        try
        {
            string archive = installation.Uninstall();
            MessageBox.Show(this, "EchoAwake is no longer running or installed.\r\n\r\n" +
                (archive == null ? "There were no program files to archive." : "Program files and logs were archived to:\r\n" + archive), "EchoAwake");
            Close();
        }
        catch (Exception error) { MessageBox.Show(this, "Uninstall was not completed.\r\n\r\n" + error.Message, "EchoAwake", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}

static class EchoAwakeSetup
{
    internal static byte[] ResourceBytes(string name)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            if (stream == null) throw new IOException("The installer is missing its " + name + " resource.");
            using (var result = new MemoryStream()) { stream.CopyTo(result); return result.ToArray(); }
        }
    }
    internal static string ResourceText(string name) { return Encoding.UTF8.GetString(ResourceBytes(name)); }

    internal static bool RelaunchOutside(string root, string argument, string maintenanceDirectory = null)
    {
        string self = Path.GetFullPath(Application.ExecutablePath);
        if (!self.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        string handoff = Path.Combine(UserStorage.MaintenanceDirectory(maintenanceDirectory), "handoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(handoff);
        string outside = Path.Combine(handoff, "EchoAwake-Setup.exe");
        File.Copy(self, outside);
        Environment.CurrentDirectory = handoff;
        Process.Start(new ProcessStartInfo(outside, argument + " --wait-for " + Process.GetCurrentProcess().Id) {
            UseShellExecute = false, WorkingDirectory = handoff
        });
        return true;
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            bool uninstall = false; string device = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--uninstall") uninstall = true;
                else if (args[i] == "--device" && i + 1 < args.Length) device = args[++i];
                else if (args[i] == "--wait-for" && i + 1 < args.Length)
                {
                    int id = Int32.Parse(args[++i]);
                    try { using (Process parent = Process.GetProcessById(id)) if (!parent.WaitForExit(10000)) throw new IOException("Close the other setup window and retry."); }
                    catch (ArgumentException) { }
                }
                else throw new ArgumentException("Unknown setup option: " + args[i]);
            }
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "EchoAwake");
            if (uninstall && RelaunchOutside(root, "--uninstall")) return 0;
            using (UserStorage.AcquireSetupLock())
            {
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                var host = new WindowsInstallationHost();
                using (var window = new SetupWindow(new Installation(root, host), host, device, uninstall))
                {
                    if (uninstall) window.Shown += (sender, eventArgs) => window.UninstallClicked();
                    Application.Run(window);
                }
            }
            return 0;
        }
        catch (Exception error) { MessageBox.Show(error.Message, "EchoAwake setup", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }
}
