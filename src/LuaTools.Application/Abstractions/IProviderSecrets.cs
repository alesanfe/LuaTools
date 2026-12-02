namespace LuaTools.Application.Abstractions;

/// <summary>PORT-001: read-side seam for provider API keys (Hubcap etc.). Implemented by
/// SettingsService — sources never read settings.json directly.</summary>
public interface IProviderSecrets
{
    string? HubcapApiKey { get; }

    /// <summary>The credential stored under <paramref name="keyId"/> ("ryuu", "depotbox", …), or
    /// null when the user never configured one. Keyed pack sources name a slot in their
    /// <c>auth.key</c> and read it through here — the secret itself never lives in the pack file.</summary>
    string? KeyFor(string keyId) => keyId is "hubcap" ? HubcapApiKey : null;
}
