// WOR-0528: every P/Invoke here is a Windows system library, so a library is only ever looked for in System32 (CA5392).
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
