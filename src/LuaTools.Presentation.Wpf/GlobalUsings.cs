// Layered split (BACKLOG §7): the pure contracts live in LuaTools.Domain / LuaTools.Application.
// These globals keep the presentation code readable without repeating the core namespaces in
// every file. Verified: no type-name collisions between the core assemblies and LuaTools.Presentation.
global using LuaTools.Application.Abstractions;
global using LuaTools.Application.Sources;
global using LuaTools.Domain;
global using LuaTools.Domain.AppInfo;
global using LuaTools.Domain.Compat;
global using LuaTools.Domain.Depots;
global using LuaTools.Domain.Downloads;
global using LuaTools.Domain.Lua;
global using LuaTools.Domain.Manifests;
global using LuaTools.Infrastructure.Caching;
global using LuaTools.Infrastructure.Configuration;
global using LuaTools.Infrastructure.Downloads;
global using LuaTools.Infrastructure.FileSystem;
global using LuaTools.Infrastructure.Logging;
global using LuaTools.Infrastructure.Telemetry;
global using LuaTools.Infrastructure.Network;
global using LuaTools.Infrastructure.Platform;
global using LuaTools.Infrastructure.Processes;
global using LuaTools.Infrastructure.Security;
global using LuaTools.Infrastructure.Time;
global using LuaTools.Domain.Diagnostics;
global using LuaTools.Infrastructure.Sources;
global using LuaTools.Infrastructure.Cli;
global using LuaTools.Infrastructure.Diagnostics;
