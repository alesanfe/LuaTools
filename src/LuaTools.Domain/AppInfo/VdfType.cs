using System.IO;
using System.Text;

namespace LuaTools.Domain.AppInfo;


/// <summary>Value markers used by Valve's binary KeyValues (the format inside appinfo.vdf).</summary>
public enum VdfType : byte
{
    Table = 0x00,
    String = 0x01,
    Int32 = 0x02,
    Float = 0x03,
    Pointer = 0x04,
    WString = 0x05,
    Color = 0x06,
    UInt64 = 0x07,
    End = 0x08,
    Int64 = 0x0A,
    EndAlt = 0x0B,
}
