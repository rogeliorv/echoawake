using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.CodeDom.Compiler;
using Microsoft.CSharp;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;

static class SetupTests
{
    sealed class PreviewWindow : SetupWindow
    {
        internal PreviewWindow(Installation installation, IInstallationHost host) : base(installation, host) { }
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    sealed class FakeHost : IInstallationHost
    {
        internal Registration State = new Registration();
        internal bool Running, FailRegister, FailStart, FailUnregister, FailStopAfterStopping;
        internal int Starts;
        internal string LastArguments;
        public Registration Capture()
        {
            return new Registration { Startup = State.Startup, Shortcut = State.Shortcut,
                Uninstall = new Dictionary<string, object>(State.Uninstall) };
        }
        public void Register(string root, bool startup)
        {
            State.Startup = startup ? Installation.Quote(Path.Combine(root, "EchoAwake.exe")) + " --log" : null;
            State.Uninstall["DisplayName"] = "EchoAwake";
            State.Shortcut = new byte[] { 1, 2, 3 };
            if (FailRegister) { FailRegister = false; throw new IOException("simulated registry failure"); }
        }
        public void Restore(Registration registration) { State = registration; }
        public void Unregister()
        {
            State = new Registration();
            if (FailUnregister) { FailUnregister = false; throw new IOException("simulated removal failure"); }
        }
        public bool Stop(string executable, Action stopped = null)
        {
            bool previous = Running; Running = false;
            if (previous && stopped != null) stopped();
            if (FailStopAfterStopping) { FailStopAfterStopping = false; throw new IOException("simulated partial stop"); }
            return previous;
        }
        public void Start(string executable, string arguments)
        {
            Starts++;
            LastArguments = arguments;
            if (FailStart) { FailStart = false; throw new IOException("simulated launch failure"); }
            Running = true;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
    static int checks;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string link, string target, IntPtr security);
    static void Assert(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    static byte[] Bytes(string value) { return Encoding.UTF8.GetBytes(value); }
    static Installation TestInstallation(string root, IInstallationHost host)
    {
        return new Installation(root, host, UserStorage.MaintenanceDirectory(Path.Combine(Path.GetDirectoryName(root), "maintenance")));
    }
    static void ExpectFailure(Action action)
    {
        bool failed = false;
        try { action(); } catch (IOException) { failed = true; }
        Assert(failed, "expected installation failure");
    }

    static void NativeIntegration(string sandbox)
    {
        string worker = Path.Combine(sandbox, "worker.exe");
        using (var compiler = new CSharpCodeProvider())
        {
            var options = new CompilerParameters { GenerateExecutable = true, OutputAssembly = worker, CompilerOptions = "/platform:x86 /optimize" };
            CompilerResults result = compiler.CompileAssemblyFromSource(options,
                "class Worker { static void Main() { System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); } }");
            Assert(!result.Errors.HasErrors, "native test worker compilation");
        }
        string root = Path.Combine(sandbox, "native", "EchoAwake");
        string sentinelRoot = Path.Combine(sandbox, "sentinel"); Directory.CreateDirectory(sentinelRoot);
        string sentinelExe = Path.Combine(sentinelRoot, "EchoAwake.exe"); File.Copy(worker, sentinelExe);
        string shortcut = Path.Combine(sandbox, "test-shortcut.lnk");
        var host = new WindowsInstallationHost(".Test-" + Guid.NewGuid().ToString("N"), shortcut,
            UserStorage.MaintenanceDirectory(Path.Combine(sandbox, "native", "maintenance")));
        var installation = TestInstallation(root, host);
        using (Process sentinel = Process.Start(new ProcessStartInfo(sentinelExe) { UseShellExecute = false, CreateNoWindow = true }))
        {
            try
            {
                installation.Install(File.ReadAllBytes(worker), Bytes("maintenance-test"), "Test output", true);
                Registration registration = host.Capture();
                Assert(registration.Startup == Installation.Quote(Path.Combine(root, "EchoAwake.exe")) + " --log", "native sign-in registration");
                Assert((string)registration.Uninstall["DisplayVersion"] == ReleaseInfo.Version && (int)registration.Uninstall["NoModify"] == 1,
                    "native uninstall registration");
                Assert(File.Exists(shortcut) && registration.Shortcut.Length > 0, "native Start shortcut creation");
                using (var locked = new FileStream(shortcut, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ExpectFailure(() => installation.Install(File.ReadAllBytes(worker), Bytes("replacement"), "Changed", false));
                    Assert(host.Capture().Startup == registration.Startup, "locked shortcut rollback restores startup");
                    Assert(host.Capture().Uninstall.Count == registration.Uninstall.Count, "locked shortcut rollback preserves uninstall entry");
                }
                installation.Install(File.ReadAllBytes(worker), Bytes("maintenance-test2"), "Updated output", false);
                Assert(host.Capture().Startup == null && !sentinel.HasExited, "native upgrade disables startup and stops only the exact target");
                using (var locked = new FileStream(shortcut, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ExpectFailure(() => installation.Uninstall());
                    Assert(Directory.Exists(root) && host.Capture().Uninstall.Count != 0, "locked shortcut uninstall restores usable registration");
                }
                Environment.CurrentDirectory = root;
                string archive = installation.Uninstall();
                Assert(Directory.Exists(archive) && !Directory.Exists(root) && !File.Exists(shortcut), "native uninstall archive and shortcut removal");
                Assert(host.Capture().Uninstall.Count == 0 && !sentinel.HasExited, "native uninstall cleanup leaves unrelated process running");
            }
            finally
            {
                host.Stop(Path.Combine(root, "EchoAwake.exe")); host.Unregister();
                if (!sentinel.HasExited) { sentinel.Kill(); sentinel.WaitForExit(); }
            }
        }
    }

    static void SecurityAndSourceTests(string sandbox, string sourceRoot)
    {
        string privateRoot = UserStorage.MaintenanceDirectory(Path.Combine(sandbox, "private-maintenance"));
        string legacyName = @"Local\EchoAwake.LockRegression." + Guid.NewGuid().ToString("N");
        string log = Path.Combine(sandbox, "regular.log");
        UserStorage.AppendLog(log, "one"); UserStorage.AppendLog(log, "two");
        Assert(File.ReadAllLines(log).Length == 2, "regular log appends normally");
        string target = Path.Combine(sandbox, "personal.txt"); File.WriteAllText(target, "unchanged");
        string alias = Path.Combine(sandbox, "linked.log");
        if (CreateHardLink(alias, target, IntPtr.Zero))
        {
            ExpectFailure(() => UserStorage.AppendLog(alias, "must not append"));
            Assert(File.ReadAllText(target) == "unchanged", "linked log cannot overwrite another file");
        }
        else Console.WriteLine("Hard-link check unavailable on this filesystem: " + Marshal.GetLastWin32Error());
        string shortcut = Path.Combine(sandbox, "hardlink-shortcut.lnk");
        string original = Path.Combine(sandbox, "original-shortcut.lnk");
        var host = new WindowsInstallationHost(".LinkTest-" + Guid.NewGuid().ToString("N"), shortcut, privateRoot);
        try
        {
            host.Register(Path.Combine(sandbox, "old-install"), false);
            File.Move(shortcut, original);
            byte[] originalBytes = File.ReadAllBytes(original);
            if (CreateHardLink(shortcut, original, IntPtr.Zero))
            {
                host.Register(Path.Combine(sandbox, "new-install"), false);
                Assert(Installation.SameBytes(original, originalBytes), "shortcut registration does not modify a hardlink target");
            }
        }
        finally { host.Unregister(); }
        using (UserStorage.AcquireSetupLock(privateRoot, legacyName))
            ExpectFailure(() => { using (UserStorage.AcquireSetupLock(privateRoot, legacyName)) { } });
        using (UserStorage.AcquireSetupLock(privateRoot, legacyName)) Assert(true, "setup lock can be reacquired");
        using (new System.Threading.Mutex(false, legacyName))
            ExpectFailure(() => { using (UserStorage.AcquireSetupLock(privateRoot, legacyName)) { } });
        using (UserStorage.AcquireSetupLock(privateRoot, legacyName)) Assert(true, "legacy compatibility guard releases failed acquisition");
        using (new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, legacyName))
            using (UserStorage.AcquireSetupLock(privateRoot, legacyName)) Assert(true, "untrusted legacy object type cannot block private setup lock");
        DirectorySecurity security = Directory.GetAccessControl(privateRoot);
        Assert(security.AreAccessRulesProtected && WindowsIdentity.GetCurrent().User.Equals(security.GetOwner(typeof(SecurityIdentifier))),
            "maintenance directory has protected current-user permissions");
        if (sourceRoot == null) return;
        string probeDirectory = Path.Combine(sandbox, "handoff-probe"); Directory.CreateDirectory(probeDirectory);
        string probeSource = Path.Combine(probeDirectory, "Probe.cs");
        File.WriteAllText(probeSource, @"
using System;
using System.IO;
using System.Windows.Forms;
class HandoffProbe {
    [STAThread] static int Main(string[] args) {
        if (args[0] == ""--probe-write"") {
            File.WriteAllLines(args[1] + "".pending"", new[] { Application.ExecutablePath, Environment.CurrentDirectory });
            File.Move(args[1] + "".pending"", args[1]);
            return 0;
        }
        return EchoAwakeSetup.RelaunchOutside(Path.GetDirectoryName(Application.ExecutablePath),
            ""--probe-write "" + Installation.Quote(args[1]), args[2]) ? 0 : 1;
    }
}");
        string executable = Path.Combine(probeDirectory, "HandoffProbe.exe");
        using (var compiler = new CSharpCodeProvider())
        {
            var options = new CompilerParameters { GenerateExecutable = true, OutputAssembly = executable,
                CompilerOptions = "/target:winexe /main:HandoffProbe /win32manifest:" + Installation.Quote(Path.Combine(sourceRoot, "app.manifest")) };
            options.ReferencedAssemblies.Add("System.dll"); options.ReferencedAssemblies.Add("System.Core.dll");
            options.ReferencedAssemblies.Add("System.Windows.Forms.dll"); options.ReferencedAssemblies.Add("System.Drawing.dll");
            var files = new List<string> { probeSource };
            foreach (string name in new[] { "EchoAwake.cs", "Setup.cs", "BluetoothResync.cs", "ResyncControl.cs", "UserStorage.cs", "AssemblyInfo.cs" }) files.Add(Path.Combine(sourceRoot, name));
            CompilerResults result = compiler.CompileAssemblyFromFile(options, files.ToArray());
            foreach (CompilerError error in result.Errors) if (!error.IsWarning) Console.Error.WriteLine(error);
            Assert(!result.Errors.HasErrors, "private handoff probe builds");
        }
        string marker = Path.Combine(probeDirectory, "handoff.txt");
        using (Process process = Process.Start(new ProcessStartInfo(executable, "--parent " + Installation.Quote(marker) + " " + Installation.Quote(privateRoot)) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = probeDirectory }))
        { Assert(process.WaitForExit(10000) && process.ExitCode == 0, "private handoff launches"); }
        Assert(System.Threading.SpinWait.SpinUntil(() => File.Exists(marker), 10000), "private helper executes without a window");
        string[] handoff = File.ReadAllLines(marker);
        string trusted = privateRoot + Path.DirectorySeparatorChar;
        Assert(handoff.Length == 2 && handoff[0].StartsWith(trusted, StringComparison.OrdinalIgnoreCase) &&
            handoff[1].StartsWith(trusted, StringComparison.OrdinalIgnoreCase), "helper executable and working directory stay private");
        string source = Path.Combine(sandbox, "source (review) & files"); Directory.CreateDirectory(source);
        foreach (string name in new[] { "EchoAwake.cs", "Setup.cs", "BluetoothResync.cs", "ResyncControl.cs", "UserStorage.cs", "AssemblyInfo.cs", "app.manifest", "LICENSE", "install.cmd" })
            File.Copy(Path.Combine(sourceRoot, name), Path.Combine(source, name));
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec"), "/d /c \"\"" + Path.Combine(source, "install.cmd") + "\" --build-only\"") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = sandbox
        };
        using (Process process = Process.Start(start))
        {
            Task<string> stdout = Task.Factory.StartNew(() => process.StandardOutput.ReadToEnd());
            Task<string> stderr = Task.Factory.StartNew(() => process.StandardError.ReadToEnd());
            if (!process.WaitForExit(30000)) { process.Kill(); throw new IOException("Source wrapper test did not finish."); }
            Assert(process.ExitCode == 0 && stdout.Result.Contains("Built installer: \""), "source build handles spaces, parentheses and ampersands: " + stderr.Result);
        }
        string applicationDirectory = Directory.GetDirectories(Path.Combine(source, "dist"), "source-*")[0];
        string application = Path.Combine(applicationDirectory, "EchoAwake.exe");
        string settings = Path.Combine(applicationDirectory, "device.txt"); File.WriteAllText(settings, " \r\n");
        string[] output = RunConsole(application, "--list", 1);
        Assert(output[1].Contains("Cannot list audio outputs:") && !output[1].Contains("Unhandled Exception"), "blank settings produce a controlled CLI error");
        using (var locked = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            output = RunConsole(application, "--device NoMatchingRegressionOutput --list", 1);
            Assert(output[0].Contains("No output device matches") && output[1].Length == 0, "actual CLI override bypasses locked settings");
            output = RunConsole(application, "--device \"\" --list", 2);
            Assert(output[1].Contains("nonempty output name"), "empty CLI names are rejected before settings are read");
        }
    }

    static string[] RunConsole(string executable, string arguments, int expectedExit)
    {
        using (Process process = Process.Start(new ProcessStartInfo(executable, arguments) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
        {
            Task<string> stdout = Task.Factory.StartNew(() => process.StandardOutput.ReadToEnd());
            Task<string> stderr = Task.Factory.StartNew(() => process.StandardError.ReadToEnd());
            if (!process.WaitForExit(30000)) { process.Kill(); throw new IOException("CLI regression did not finish."); }
            Assert(process.ExitCode == expectedExit, "CLI exit code: " + stderr.Result);
            return new[] { stdout.Result, stderr.Result };
        }
    }

    internal static void Run(string sourceRoot)
    {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        string sandbox = Path.Combine(Path.GetTempPath(), "EchoAwake-installer-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        var outputs = new[] { new EchoAwake.AudioOutput { Name = "Backup Speakers (Echo Dot)", Id = "backup" },
            new EchoAwake.AudioOutput { Name = "Speakers (Echo Dot)", Id = "chosen" } };
        Assert(EchoAwake.SelectOutput(outputs, new EchoAwake.AudioOutput { Name = "Speakers (Echo Dot)" }) == 1, "exact output name outranks substring");
        Assert(EchoAwake.SelectOutput(outputs, new EchoAwake.AudioOutput { Name = "Speakers (Echo Dot)", Id = "chosen" }) == 1, "chosen endpoint identity wins");
        Assert(EchoAwake.SelectOutput(outputs, new EchoAwake.AudioOutput { Name = "Speakers (Echo Dot)", Id = "disconnected" }) == -1, "missing endpoint never retargets a different device");
        outputs[0].Name = outputs[1].Name;
        Assert(EchoAwake.SelectOutput(outputs, new EchoAwake.AudioOutput { Name = outputs[0].Name, Id = "chosen" }) == 1, "duplicate friendly names remain distinguishable");
        foreach (string value in new[] { "Echo", "Speakers (Echo Dot)", "", "a\"b", @"C:\a b\", @"x\\\" + '"' + "y" })
        {
            int count;
            IntPtr argv = CommandLineToArgvW("program " + Installation.Quote(value), out count);
            try { Assert(count == 2 && Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, IntPtr.Size)) == value, "Windows argument quoting"); }
            finally { LocalFree(argv); }
        }

        var host = new FakeHost();
        host.State.Startup = "\"old.exe\" --log --device \"Kitchen speaker\"";
        var installation = TestInstallation(Path.Combine(sandbox, "fresh", "EchoAwake"), host);
        Assert(installation.Device == "Kitchen speaker", "legacy device selection imported from Run arguments");
        installation.Install(Bytes("app-v1"), Bytes("setup-v1"), "Speakers (Echo Dot)", true);
        Assert(File.ReadAllText(Path.Combine(installation.Root, "EchoAwake.exe")) == "app-v1", "fresh application installed");
        Assert(File.ReadAllText(Path.Combine(installation.Root, "EchoAwake-Setup.exe")) == "setup-v1", "maintenance installed");
        Assert(installation.Device == "Speakers (Echo Dot)" && host.Running && host.State.Startup != null, "fresh configuration and startup");
        File.WriteAllText(Path.Combine(installation.Root, "EchoAwake.log"), "preserve this log");
        installation.Install(Bytes("app-v2"), Bytes("setup-v2"), "Kitchen", false);
        Assert(host.State.Startup == null && installation.Device == "Kitchen", "startup can be disabled");
        Assert(File.ReadAllText(Path.Combine(installation.Root, "EchoAwake.log")) == "preserve this log", "upgrade preserves logs");
        bool archived = false;
        foreach (string file in Directory.GetFiles(Path.Combine(installation.Root, "archive"), "EchoAwake.exe", SearchOption.AllDirectories))
            if (File.ReadAllText(file) == "app-v1") archived = true;
        Assert(archived, "upgrade archives previous executable");

        foreach (bool registerFailure in new[] { true, false })
        {
            host.FailRegister = registerFailure; host.FailStart = !registerFailure;
            ExpectFailure(() => installation.Install(Bytes("broken"), Bytes("broken-setup"), "Changed", true));
            Assert(File.ReadAllText(Path.Combine(installation.Root, "EchoAwake.exe")) == "app-v2", "rollback restores app");
            Assert(File.ReadAllText(Path.Combine(installation.Root, "EchoAwake-Setup.exe")) == "setup-v2", "rollback restores maintenance");
            Assert(installation.Device == "Kitchen" && host.State.Startup == null && host.Running, "rollback restores settings and running state");
        }
        host.FailUnregister = true;
        ExpectFailure(() => installation.Uninstall());
        Assert(Directory.Exists(installation.Root) && host.Running && host.State.Uninstall.ContainsKey("DisplayName"), "failed uninstall remains usable");
        string archivePath = installation.Uninstall();
        Assert(!Directory.Exists(installation.Root) && Directory.Exists(archivePath), "uninstall archives entire installation");
        Assert(File.ReadAllText(Path.Combine(archivePath, "EchoAwake.log")) == "preserve this log", "uninstall preserves log");
        Assert(host.State.Startup == null && host.State.Uninstall.Count == 0 && !host.Running, "uninstall removes registrations and process");

        var failedHost = new FakeHost { FailRegister = true };
        var freshFailure = TestInstallation(Path.Combine(sandbox, "failed", "EchoAwake"), failedHost);
        ExpectFailure(() => freshFailure.Install(Bytes("bad"), Bytes("bad"), "(Echo", true));
        Assert(!File.Exists(Path.Combine(freshFailure.Root, "EchoAwake.exe")) && failedHost.State.Uninstall.Count == 0, "fresh failure leaves no active install");
        bool invalid = false;
        try { freshFailure.Install(Bytes("bad"), Bytes("bad"), "\r\n", true); } catch (ArgumentException) { invalid = true; }
        Assert(invalid, "invalid device input rejected");
        host = new FakeHost();
        var partial = TestInstallation(Path.Combine(sandbox, "partial", "EchoAwake"), host);
        partial.Install(Bytes("original"), Bytes("maintenance"), "Chosen", true, "endpoint-id");
        Assert(EchoAwake.ReadSelection(partial.Root).Id == "endpoint-id", "selected endpoint identity persisted");
        host.FailStopAfterStopping = true;
        ExpectFailure(() => partial.Install(Bytes("replacement"), Bytes("new maintenance"), "Other", true));
        Assert(host.Running && EchoAwake.ReadSelection(partial.Root).Id == "endpoint-id", "partial upgrade stop restores running worker and endpoint");
        host.FailStopAfterStopping = true;
        ExpectFailure(() => partial.Uninstall());
        Assert(host.Running && Directory.Exists(partial.Root), "partial uninstall stop restores running worker");
        using (var locked = new FileStream(Path.Combine(partial.Root, "device.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert(EchoAwake.ResolveSelection(partial.Root, "Explicit output").Name == "Explicit output", "explicit CLI output bypasses locked settings");
            bool settingsFailed = false;
            try { EchoAwake.ReadSelection(partial.Root); } catch (IOException) { settingsFailed = true; }
            Assert(settingsFailed, "unreadable settings must not silently target another device");
            using (var window = new SetupWindow(partial, host, null, true))
                Assert(window.Text == "EchoAwake Setup", "uninstall opens without reading locked settings");
        }
        File.WriteAllText(Path.Combine(partial.Root, "device.txt"), "Manual change");
        Assert(EchoAwake.ReadSelection(partial.Root).Id == null, "manual name change clears stale endpoint binding");
        using (var window = new SetupWindow(partial, host, "Manual change"))
            Assert(window.ChosenOutput.Id == null && window.ChosenOutput.Name == "Manual change", "explicit name selection is not converted into endpoint binding");
        EchoAwake.AudioOutput[] active = EchoAwake.Outputs();
        if (active.Length != 0)
        {
            using (var window = new SetupWindow(partial, host, active[0].Name))
                Assert(window.ChosenOutput.Id == null && window.ChosenOutput.Name == active[0].Name, "matching CLI preset stays in name mode");
            File.WriteAllText(Path.Combine(partial.Root, "device.txt"), active[0].Name);
            using (var window = new SetupWindow(partial, host))
                Assert(window.ChosenOutput.Id == null && window.ChosenOutput.Name == active[0].Name, "saved name mode survives an ordinary refresh");
        }
        File.WriteAllText(Path.Combine(partial.Root, "device.txt"), " \r\n");
        bool invalidSettings = false;
        try { EchoAwake.ReadSelection(partial.Root); } catch (InvalidDataException) { invalidSettings = true; }
        Assert(invalidSettings, "empty settings are reported without silently choosing another output");
        using (var window = new SetupWindow(partial, host))
            Assert(!String.IsNullOrWhiteSpace(window.ChosenOutput.Name), "setup can repair blank settings");
        string legacyRoot = Path.Combine(sandbox, "legacy", "EchoAwake"); Directory.CreateDirectory(legacyRoot);
        File.WriteAllText(Path.Combine(legacyRoot, "EchoAwake.exe"), "legacy app");
        var legacyHost = new FakeHost { Running = true, FailUnregister = true };
        legacyHost.State.Startup = Installation.Quote(Path.Combine(legacyRoot, "EchoAwake.exe")) + " --log --device \"Kitchen speaker\"";
        var legacy = TestInstallation(legacyRoot, legacyHost);
        ExpectFailure(() => legacy.Uninstall());
        Assert(legacyHost.LastArguments == "--log --device \"Kitchen speaker\"" && legacyHost.Running, "failed legacy uninstall restarts original selected output");
        SecurityAndSourceTests(sandbox, sourceRoot);

        Assert(Marshal.SizeOf(typeof(BluetoothResync.Property)) == 24, "Bluetooth KS property layout");
        Assert(!ResyncControl.Due(9999999, 0), "disabled interval never resyncs");
        Assert(!ResyncControl.Due(59999, 1) && ResyncControl.Due(60000, 1), "resync uses the configured elapsed-time boundary");
        Assert(!ResyncControl.Due(1799999, 30) && ResyncControl.Due(1800000, 30), "thirty-minute schedule boundary");
        string requests = Path.Combine(sandbox, "requests"); Directory.CreateDirectory(requests);
        Assert(ResyncControl.ReadMinutes(requests) == 0, "automatic reconnect is opt-in");
        ResyncControl.Request(requests, "endpoint-a"); Assert(ResyncControl.Consume(requests, "endpoint-a"), "manual resync is consumed");
        Assert(!ResyncControl.Consume(requests, "endpoint-a"), "manual resync is not repeated");
        ResyncControl.Request(requests, "endpoint-a"); ResyncControl.Request(requests, "endpoint-a");
        Assert(ResyncControl.Consume(requests, "endpoint-a") && !ResyncControl.Consume(requests, "endpoint-a"), "concurrent manual requests coalesce");
        Assert(Directory.GetFiles(Path.Combine(requests, "archive", "resync-requests")).Length == 2, "processed requests are archived");
        foreach (string value in new[] { "-1", "1441", "invalid", "1.5" })
        {
            File.WriteAllText(Path.Combine(requests, "resync-minutes.txt"), value);
            bool rejected = false; try { ResyncControl.ReadMinutes(requests); } catch (InvalidDataException) { rejected = true; }
            Assert(rejected, "invalid reconnect interval rejected");
        }
        var timerHost = new FakeHost();
        var timerInstall = TestInstallation(Path.Combine(sandbox, "timer", "EchoAwake"), timerHost);
        timerInstall.Install(Bytes("worker"), Bytes("setup"), "Offline timer output", true, "offline-endpoint", 30);
        Assert(ResyncControl.ReadMinutes(timerInstall.Root) == 30, "installer saves reconnect interval");
        timerHost.FailStart = true;
        ExpectFailure(() => timerInstall.Install(Bytes("replacement"), Bytes("replacement"), "Offline timer output", true, "offline-endpoint", 60));
        Assert(ResyncControl.ReadMinutes(timerInstall.Root) == 30, "failed update restores reconnect interval");
        timerInstall.Install(Bytes("worker2"), Bytes("setup2"), "Offline timer output", true, "offline-endpoint");
        Assert(ResyncControl.ReadMinutes(timerInstall.Root) == 30, "older installation callers preserve interval");
        timerInstall.Install(Bytes("worker3"), Bytes("setup3"), "Offline timer output", true, "offline-endpoint", 0);
        Assert(ResyncControl.ReadMinutes(timerInstall.Root) == 0, "automatic reconnect can be disabled");
        var operations = new List<string>();
        BluetoothResync.Perform(() => operations.Add("disconnect"), () => true, () => operations.Add("reconnect"), () => true, () => operations.Add("settle"));
        Assert(String.Join(",", operations) == "disconnect,settle,reconnect", "resync operation ordering");
        bool reconnected = false;
        ExpectFailure(() => BluetoothResync.Perform(() => { }, () => { throw new IOException("query failed"); }, () => reconnected = true, () => true, () => { }));
        Assert(reconnected, "reconnect attempted even if disconnect observation fails");
        ResyncControl.Request(requests, "endpoint-b"); Assert(!ResyncControl.Consume(requests, "endpoint-a"), "requests cannot reconnect a different endpoint");
        reconnected = false;
        ExpectFailure(() => BluetoothResync.Perform(() => { throw new IOException("disconnect failed"); }, () => true, () => reconnected = true, () => true, () => { }));
        Assert(reconnected, "reconnect attempted if disconnect itself reports an error");
        string lockName;
        using (var hash = System.Security.Cryptography.SHA256.Create())
            lockName = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath("lock-test.exe").ToUpperInvariant()))).Replace("-", "");
        bool exclusive = false;
        using (ResyncControl.AudioLease("lock-test.exe"))
            try { using (File.Open(Path.Combine(UserStorage.MaintenanceDirectory(), "audio-" + lockName + ".lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
            catch (IOException) { exclusive = true; }
        Assert(exclusive, "installer and reconnect lease is exclusive");
        bool unverified = false;
        try { BluetoothResync.Perform(() => { }, () => false, () => { }, () => true, () => { }); } catch (InvalidOperationException) { unverified = true; }
        Assert(unverified, "request success alone is not a verified reset");
        bool timeout = false;
        try { BluetoothResync.Perform(() => { }, () => true, () => { }, () => false, () => { }); } catch (TimeoutException) { timeout = true; }
        Assert(timeout, "failed reconnection is reported");
        string workingDirectory = Environment.CurrentDirectory;
        try { NativeIntegration(sandbox); } finally { Environment.CurrentDirectory = workingDirectory; }
        Application.EnableVisualStyles();
        using (var window = new PreviewWindow(TestInstallation(Path.Combine(sandbox, "preview", "EchoAwake"), new FakeHost()), new FakeHost()))
        using (var bitmap = new Bitmap(window.Width, window.Height))
        {
            window.ShowInTaskbar = false; window.StartPosition = FormStartPosition.Manual; window.Location = new Point(-32000, -32000);
            window.Show(); Application.DoEvents();
            window.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height)); window.Hide();
            string screenshot = Path.Combine(sandbox, "installer.png"); bitmap.Save(screenshot, ImageFormat.Png);
            Assert(bitmap.Width >= 560 && bitmap.Height >= 440, "installer screenshot dimensions");
            Console.WriteLine("Installer screenshot: " + screenshot);
        }
        Console.WriteLine("PASS: " + checks + " installer checks; install, upgrade, rollback, removal, native registry/shortcuts/process isolation and UI rendering");
        Console.WriteLine("Installer test artifacts: " + sandbox);
    }
}
