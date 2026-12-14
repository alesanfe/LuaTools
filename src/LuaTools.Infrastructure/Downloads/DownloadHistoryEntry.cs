using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

/// <summary>A finished download as shown in the Downloads tab's history list.</summary>
public partial class DownloadHistoryEntry : ObservableObject
{
    private readonly IAppStrings _strings;

    public DownloadHistoryEntry(DownloadHistoryRecord record, IAppStrings? strings = null)
    {
        Record = record;
        _strings = strings ?? NullAppStrings.Instance;
        Status = Enum.TryParse<DownloadStatus>(record.Status, out var s) ? s : DownloadStatus.Completed;
    }

    public DownloadHistoryRecord Record { get; }
    public DownloadStatus Status { get; }

    public string Id => Record.Id;
    public long AppId => Record.AppId;
    public string Title => Record.Title;
    public string SubTitle => Record.SubTitle;
    public string? Message => LocalizeLegacyKey(Record.Message);
    public bool HasMessage => !string.IsNullOrWhiteSpace(Record.Message);

    private string? LocalizeLegacyKey(string? message) => message switch
    {
        nameof(StringKey.Add_Err_Download) =>
            _strings.Format(StringKey.Add_Err_Download, _strings.Get(StringKey.Nav_SignInDiscord)),
        nameof(StringKey.Downloads_Err_Dependency) => _strings.Get(StringKey.Downloads_Err_Dependency),
        _ => message,
    };

    public bool Failed => Status is DownloadStatus.Failed;

    public string SizeLabel => Record.Bytes > 0 ? ByteFormat.Size(Record.Bytes) : "";

    public string StatusLabel => Status switch
    {
        DownloadStatus.Completed => _strings.Get(StringKey.Downloads_Status_Completed),
        DownloadStatus.Failed => _strings.Get(StringKey.Downloads_Status_Failed),
        _ => _strings.Get(StringKey.Downloads_Status_Cancelled),
    };

    /// <summary>DOW-001: same glyph+colour mapping as the live queue rows.</summary>
    public string StatusGlyph => DownloadStatusVisual.Glyph(Status);
    public string StatusColor => DownloadStatusVisual.Color(Status);

    /// <summary>LT-DIAG-001/002: the typed failure code next to the status — the stable
    /// category (http/api/net/timeout/io/abort/unexpected), null for successes.</summary>
    public string? FailureCode => Record.FailureCode;
    public bool HasFailureCode => Record.FailureCode is not null;

    /// <summary>Tool downloads carry appid 0; see <see cref="DownloadItem.CanCopyAppId"/>.</summary>
    public bool CanCopyAppId => Record.AppId > 0;

    public bool CanShowInFolder => !string.IsNullOrWhiteSpace(Record.RevealPath);

    // ── UX-001 provenance ──────────────────────────────────────────
    public string? Source => Record.Source;
    public string? Verification => Record.Verification;
    public bool HasProvenance => Source is not null || Verification is not null;

    /// <summary>"source · verification" — whichever parts exist. Source names resolve through
    /// SourceMeta display names; verification keys map to localized labels (never claims a check
    /// that did not run).</summary>
    public string ProvenanceLabel
    {
        get
        {
            var parts = new List<string>(2);
            if (Source is not null)
                parts.Add(SourceMeta.Get(Source).DisplayName ?? Source);
            if (string.Equals(Verification, "depot-hash"))
                parts.Add(_strings.Get(StringKey.Downloads_Prov_DepotVerified));
            if (string.Equals(Verification, "vault-hash"))
                parts.Add(_strings.Get(StringKey.Downloads_Prov_VaultVerified));
            return string.Join(" · ", parts);
        }
    }

    public string WhenLabel =>
        DateTimeOffset.FromUnixTimeMilliseconds(Record.CompletedAtMs).LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    public static DownloadHistoryRecord From(DownloadItem item, DownloadStatus status, IClock? clock = null) => new(
        item.Id,
        item.Job.Kind.ToString(),
        item.AppId,
        item.Title,
        item.SubTitle,
        item.BytesRead,
        status.ToString(),
        item.Message,
        (clock ?? SystemClock.Instance).UtcNow.ToUnixTimeMilliseconds(),
        item.RevealPath,
        item.Job.Source,
        item.Job.Verification,
        item.Failure?.Code);
}
