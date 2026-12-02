using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>How a mode's files are delivered/installed.</summary>
public enum ModeKind
{
    Zip,     // a single release zip to download, verify, and extract
    Manual,  // nothing is downloaded or placed. The user handles their own files
}
