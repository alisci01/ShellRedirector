using System.Runtime.Versioning;

// ShellRedirector only ever runs on Windows (WinForms, WMI, the registry), but the project sets
// GenerateAssemblyInfo to false, so nothing declares that and the platform-compatibility analyzer
// (CA1416) reads every call site as reachable on all platforms. These are the two attributes the
// SDK would emit for the net8.0-windows target if it were generating this file.
[assembly: TargetPlatform("Windows 7.0")]
[assembly: SupportedOSPlatform("Windows")]
