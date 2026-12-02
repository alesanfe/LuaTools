namespace LuaTools.Infrastructure.Goldberg;

/// <summary>Outcome of a manual schema import.</summary>
public enum SchemaImportStatus
{
    /// <summary>File validated and copied to <c>manual\{appid}.json</c> — next lookup picks it up.</summary>
    Imported,

    /// <summary>File parsed but isn't a schema payload (no achievements/stats anywhere in it).</summary>
    InvalidSchema,

    /// <summary>Source file missing or unreadable.</summary>
    SourceUnreadable,
}
