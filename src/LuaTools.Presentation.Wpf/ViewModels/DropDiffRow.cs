using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;

namespace LuaTools.Presentation.ViewModels;


/// <summary>One row in the overwrite-confirm diff (a depot/DLC the dropped lua adds or removes).</summary>
public record DropDiffRow(string Title, string Meta, bool IsDlc, bool IsShared, string SteamDbUrl);
