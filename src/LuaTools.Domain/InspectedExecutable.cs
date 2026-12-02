namespace LuaTools.Domain;

// ── SEC-002: surface executable content inside a downloaded payload BEFORE install ──
// LuaTools never runs payload content — but silently copying an .exe/.ps1 into a game folder is
// almost as bad. So the plan stage flags every executable/script, hashes it, and reports its
// Authenticode state; the UI then demands an explicit user acknowledgement.

public sealed record InspectedExecutable(
    string RelativePath,
    ExecutableKind Kind,
    string Sha256,
    SignatureStatus Signature);
