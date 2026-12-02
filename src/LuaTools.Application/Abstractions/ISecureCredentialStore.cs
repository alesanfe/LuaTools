namespace LuaTools.Application.Abstractions;

/// <summary>PORT-001: the credential-store contract — one file per secret, delete = delete it.
/// The Windows implementation is DPAPI; a port would swap the crypto, not the shape.</summary>
public interface ISecureCredentialStore
{
    bool IsConfigured(string name);
    void Set(string name, string secret);
    string? Get(string name);
    bool Delete(string name);
}
