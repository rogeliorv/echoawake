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
        internal bool Running, FailRegister, FailStart, FailUnregister;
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
        public bool Stop(string executable) { bool previous = Running; Running = false; return previous; }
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
    static void Assert(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    static byte[] Bytes(string value) { return Encoding.UTF8.GetBytes(value); }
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
        var host = new WindowsInstallationHost(".Test-" + Guid.NewGuid().ToString("N"), shortcut);
        var installation = new Installation(root, host);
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

    internal static void Run()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "EchoAwake-installer-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        foreach (string value in new[] { "Echo", "Speakers (Echo Dot)", "", "a\"b", @"C:\a b\", @"x\\\" + '"' + "y" })
        {
            int count;
            IntPtr argv = CommandLineToArgvW("program " + Installation.Quote(value), out count);
            try { Assert(count == 2 && Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, IntPtr.Size)) == value, "Windows argument quoting"); }
            finally { LocalFree(argv); }
        }

        var host = new FakeHost();
        host.State.Startup = "\"old.exe\" --log --device \"Kitchen speaker\"";
        var installation = new Installation(Path.Combine(sandbox, "fresh", "EchoAwake"), host);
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
        var freshFailure = new Installation(Path.Combine(sandbox, "failed", "EchoAwake"), failedHost);
        ExpectFailure(() => freshFailure.Install(Bytes("bad"), Bytes("bad"), "(Echo", true));
        Assert(!File.Exists(Path.Combine(freshFailure.Root, "EchoAwake.exe")) && failedHost.State.Uninstall.Count == 0, "fresh failure leaves no active install");
        bool invalid = false;
        try { freshFailure.Install(Bytes("bad"), Bytes("bad"), "\r\n", true); } catch (ArgumentException) { invalid = true; }
        Assert(invalid, "invalid device input rejected");
        string legacyRoot = Path.Combine(sandbox, "legacy", "EchoAwake"); Directory.CreateDirectory(legacyRoot);
        File.WriteAllText(Path.Combine(legacyRoot, "EchoAwake.exe"), "legacy app");
        var legacyHost = new FakeHost { Running = true, FailUnregister = true };
        legacyHost.State.Startup = Installation.Quote(Path.Combine(legacyRoot, "EchoAwake.exe")) + " --log --device \"Kitchen speaker\"";
        var legacy = new Installation(legacyRoot, legacyHost);
        ExpectFailure(() => legacy.Uninstall());
        Assert(legacyHost.LastArguments == "--log --device \"Kitchen speaker\"" && legacyHost.Running, "failed legacy uninstall restarts original selected output");

        string workingDirectory = Environment.CurrentDirectory;
        try { NativeIntegration(sandbox); } finally { Environment.CurrentDirectory = workingDirectory; }
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new PreviewWindow(new Installation(Path.Combine(sandbox, "preview", "EchoAwake"), new FakeHost()), new FakeHost()))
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
