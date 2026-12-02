// Infrastructure internals reference each other across feature folders; globals keep the
// cross-folder reads flat. Sibling namespaces only — GUI/WPF types must NEVER resolve here.
global using LuaTools.Application.Abstractions;
global using LuaTools.Application.Sources;
global using LuaTools.Domain;
global using LuaTools.Domain.Depots;
global using LuaTools.Domain.AppInfo;
global using LuaTools.Domain.Downloads;
global using LuaTools.Domain.Lua;
global using LuaTools.Infrastructure.Caching;
global using LuaTools.Infrastructure.Configuration;
global using LuaTools.Infrastructure.Downloads;
global using LuaTools.Infrastructure.FileSystem;
global using LuaTools.Infrastructure.Logging;
global using LuaTools.Infrastructure.Telemetry;
global using LuaTools.Infrastructure.Network;
global using LuaTools.Infrastructure.Diagnostics;
global using LuaTools.Infrastructure.Platform;
global using LuaTools.Infrastructure.Processes;
global using LuaTools.Infrastructure.Security;
global using LuaTools.Infrastructure.Time;
