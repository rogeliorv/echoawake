using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

static class ResyncControl
{
    internal static int ReadMinutes(string directory)
    {
        string text = EchoAwake.OptionalText(Path.Combine(directory, "resync-minutes.txt"));
        if (text == null) return 0;
        int minutes;
        if (!Int32.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes < 0 || minutes > 1440)
            throw new InvalidDataException("Resync interval must be between 0 and 1440 minutes.");
        return minutes;
    }

    internal static bool Due(long elapsedMilliseconds, int minutes)
    { return minutes > 0 && elapsedMilliseconds >= (long)minutes * 60000; }

    internal static void Request(string directory, string endpointId)
    {
        string target = Path.Combine(directory, "resync.request");
        string staged = target + "." + Guid.NewGuid().ToString("N");
        using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
        {
            byte[] data = Encoding.UTF8.GetBytes(endpointId);
            stream.Write(data, 0, data.Length); stream.Flush(true);
        }
        for (int attempt = 0; ; attempt++)
            try { if (File.Exists(target)) File.Replace(staged, target, null); else File.Move(staged, target); break; }
            catch (IOException) { if (attempt >= 4) throw; }
    }

    internal static bool Consume(string directory, string endpointId)
    {
        string path = Path.Combine(directory, "resync.request");
        if (!File.Exists(path)) return false;
        string archive = Path.Combine(directory, "archive", "resync-requests"); Directory.CreateDirectory(archive);
        string archived = Path.Combine(archive, Guid.NewGuid().ToString("N") + ".request"); try { File.Move(path, archived); return String.Equals(File.ReadAllText(archived), endpointId, StringComparison.Ordinal); }
        catch (FileNotFoundException) { return false; }
    }

    internal static IDisposable AudioLease(string executable)
    {
        string name;
        using (var hash = System.Security.Cryptography.SHA256.Create())
            name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(executable).ToUpperInvariant()))).Replace("-", "");
        string path = Path.Combine(UserStorage.MaintenanceDirectory(), "audio-" + name + ".lock");
        var age = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { if (age.ElapsedMilliseconds >= 35000) throw; System.Threading.Thread.Sleep(100); }
        }
    }
    internal static bool WorkerAtPath(string executable)
    {
        int current = Process.GetCurrentProcess().Id;
        foreach (Process process in Process.GetProcessesByName("EchoAwake"))
            using (process)
                try
                {
                    if (process.Id != current &&
                        String.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
        return false;
    }
}
