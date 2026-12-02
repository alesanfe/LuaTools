#if NET8_0 && !WINDOWS
// LT-LINUX-002: on the platform-neutral target the WHOLE assembly is declared
// Windows-only. Call sites to Registry/DPAPI/Velopack therefore satisfy CA1416,
// and — more importantly — any new un-annotated platform API introduced without
// thinking stays inside this declared boundary instead of compiling by accident.
// A real Linux port drops this attribute and implements the seam interfaces
// (IRegistry, ISecretStore, IUpdater…) per platform.
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
