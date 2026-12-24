using System.Runtime.InteropServices;

// Part of every project. Windows functions come from the folder of Windows only. Otherwise a DLL of the same name next to the program,
// for example in the folder for downloads, would be loaded in place of the real one.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
