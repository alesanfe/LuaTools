namespace LuaTools.Domain.Depots;

/// <summary>Outcome of a Goldberg-emulator deploy over a game's Steamworks DLLs.</summary>
public record EmulatorResult(int Patched, int Skipped, int Total, string? Error)
{
    public bool Failed => Error is not null;
}
