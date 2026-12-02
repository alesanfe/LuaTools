namespace LuaTools.Application.Abstractions;


/// <summary>PORT-001: registration of the <c>luatools://</c> URL scheme behind a seam so a test
/// can assert the written keys (and a non-Windows port can substitute its own scheme handler).</summary>
public interface IProtocolRegistrationService
{
    /// <summary>The custom URL scheme both the registry writer and the deep-link parser share.</summary>
    const string ProtocolName = "luatools";

    void Register();
}
