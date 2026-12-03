using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;

namespace LuaTools.Presentation.ViewModels;


/// <summary>A featured-game card on the Add page (Steam top-sellers / new-releases strips). Clicking it
/// loads that appid's details just like picking a search result. <c>Subtitle</c> is an optional micro
/// line under the title (the library strip fills it with size + last played); null keeps the card short.</summary>
public record FeaturedItem(long AppId, string Name, string? Image, string? Subtitle = null);
