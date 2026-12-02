using System.IO;
using System.Runtime.InteropServices;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Processes;

// ── SEC-002: surface executable content inside a downloaded payload BEFORE install ──
// LuaTools never runs payload content — but silently copying an .exe/.ps1 into a game folder is
// almost as bad. So the plan stage flags every executable/script, hashes it, and reports its
// Authenticode state; the UI then demands an explicit user acknowledgement.

public static class ExecutableInspector
{
    // Extensions treated as "executable content". Kept deliberately broad on the script side —
    // a .bat in a game folder runs on double-click just as surely as an .exe.
    private static readonly HashSet<string> PeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".msi", ".sys", ".ocx", ".scr", ".cpl" };

    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".reg" };

    public static bool IsExecutablePath(string path)
    {
        string ext = Path.GetExtension(path);
        return PeExtensions.Contains(ext) || ScriptExtensions.Contains(ext);
    }

    /// <summary>
    /// Inspect a set of files (absolute paths) and return one entry per executable/script,
    /// with sha256 and — for PE files on Windows — the Authenticode verdict.
    /// </summary>
    public static IReadOnlyList<InspectedExecutable> Inspect(string baseDir, IEnumerable<string> relativePaths)
    {
        var found = new List<InspectedExecutable>();
        foreach (string rel in relativePaths)
        {
            string abs = Path.Combine(baseDir, rel);
            if (!IsExecutablePath(rel) || !File.Exists(abs)) continue;

            ExecutableKind kind = PeExtensions.Contains(Path.GetExtension(rel))
                ? ExecutableKind.Pe
                : ExecutableKind.Script;
            string hash = FileHash.Sha256(abs) ?? "";
            SignatureStatus sig = kind == ExecutableKind.Pe
                ? CheckAuthenticode(abs)
                : SignatureStatus.NotApplicable;
            found.Add(new InspectedExecutable(rel, kind, hash, sig));
        }
        return found;
    }

    // WinVerifyTrust with WINTRUST_ACTION_GENERIC_VERIFY_V2 → 0 means the PE's embedded
    // signature validates against a trusted chain. Anything else (incl. TRUST_E_NOSIGNATURE)
    // is "unsigned" for our purposes — we don't distinguish revoked vs absent, the point is
    // only to show the user "verified publisher" vs "not verified".
    private static SignatureStatus CheckAuthenticode(string path)
    {
        if (!OperatingSystem.IsWindows()) return SignatureStatus.Unknown;
        try
        {
            var actionId = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = path,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero,
            };
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(fileInfo));
            try
            {
                Marshal.StructureToPtr(fileInfo, pFile, false);
                var data = new WinTrustData
                {
                    cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                    pPolicyCallbackData = IntPtr.Zero,
                    pSIPClientData = IntPtr.Zero,
                    dwUIChoice = 2,          // WTD_UI_NONE — never pop UI from a scan
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE — offline-friendly
                    dwUnionChoice = 1,       // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 0,       // WTD_STATEACTION_IGNORE
                    hWVTStateData = IntPtr.Zero,
                    pwszURLReference = IntPtr.Zero,
                    dwProvFlags = 0,
                    dwUIContext = 0,
                };
                int result = WinVerifyTrust(IntPtr.Zero, ref actionId, ref data);
                return result == 0 ? SignatureStatus.Valid : SignatureStatus.Unsigned;
            }
            finally { Marshal.FreeHGlobal(pFile); }
        }
        catch { return SignatureStatus.Unknown; }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
    }
}
