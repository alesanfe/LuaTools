using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LuaTools.Domain.AppInfo;


/// <summary>Where one app's record sits in the file, and its parsed metadata.</summary>
public sealed record AppInfoEntry(int AppId, long Offset, int Size, uint ChangeNumber);
