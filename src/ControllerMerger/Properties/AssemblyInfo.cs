using System.Runtime.InteropServices;

// System-DLLs nur aus System32, SDL3.dll nur aus dem Programmverzeichnis laden. Ohne diese Vorgabe sucht Windows
// zuerst neben der EXE – im Downloads-Ordner könnte dort eine fremde, gleichnamige DLL liegen.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32 | DllImportSearchPath.AssemblyDirectory)]
