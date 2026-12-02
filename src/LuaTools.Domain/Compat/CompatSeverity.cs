using System.IO;
using System.Text.Json;

namespace LuaTools.Domain.Compat;


/// <summary>PORT-003: severity of a preflight finding. <c>Blocking</c> must be shown before the
/// user operates; <c>Warning</c> degrades but doesn't stop the app.</summary>
public enum CompatSeverity { Ok, Warning, Blocking }
