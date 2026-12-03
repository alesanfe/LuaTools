namespace LuaTools.Presentation.ViewModels;

/// <summary>LT-UNLOCK-012: one row of the restricted-calls section — display metadata only.</summary>
public sealed record RestrictedCallRow(
    string Function, string State, int Line, int ArgCount, string? HashPrefix, bool Commented);
