using System.Runtime.InteropServices;

// Restrict all Win32 P/Invoke resolution to Windows System32 so a portable copy cannot
// load a planted system DLL from its own directory.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
