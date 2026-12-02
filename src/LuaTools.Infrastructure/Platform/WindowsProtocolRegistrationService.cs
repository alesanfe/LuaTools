using System.IO;
using Microsoft.Win32;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Platform;


public sealed class WindowsProtocolRegistrationService : IProtocolRegistrationService
{
    private readonly IRegistryService _registry;

    public WindowsProtocolRegistrationService(IRegistryService? registry = null) =>
        _registry = registry ?? WindowsRegistryService.Instance;

    public void Register()
    {
        string exePath = Environment.ProcessPath ?? "";
        _registry.SetValue(RegistryHive.CurrentUser, RegistryView.Default,
            $@"Software\Classes\{IProtocolRegistrationService.ProtocolName}\shell\open\command",
            "", $"\"{exePath}\" \"%1\"");
        _registry.SetValue(RegistryHive.CurrentUser, RegistryView.Default,
            $@"Software\Classes\{IProtocolRegistrationService.ProtocolName}",
            "", "URL:LuaTools Protocol");
        _registry.SetValue(RegistryHive.CurrentUser, RegistryView.Default,
            $@"Software\Classes\{IProtocolRegistrationService.ProtocolName}",
            "URL Protocol", "");
    }
}
