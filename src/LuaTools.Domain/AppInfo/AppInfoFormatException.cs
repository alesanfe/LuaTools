using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LuaTools.Domain.AppInfo;


/// <summary>Thrown when appinfo.vdf isn't a format we understand. A Steam-side version bump.</summary>
public class AppInfoFormatException(string message) : Exception(message);
