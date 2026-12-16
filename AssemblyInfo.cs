using System.Reflection;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

[assembly: AssemblyTitle("EchoAwake")]
[assembly: AssemblyProduct("EchoAwake")]
[assembly: AssemblyCompany("rogeliorv")]
[assembly: AssemblyCopyright("Copyright (c) 2026 rogeliorv")]
[assembly: AssemblyVersion(ReleaseInfo.Version)]
[assembly: AssemblyFileVersion(ReleaseInfo.Version)]

static class ReleaseInfo
{
    internal const string Version = "1.0.1";
    internal const string Repository = "https://github.com/rogeliorv/echoawake";
}
