using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Smtping;

public sealed class SmtpingOptions
{
    /// <summary>Defaults to the SMTPING_API_KEY environment variable.</summary>
    public string? ApiKey { get; set; }
    public string? BaseUrl { get; set; }
    /// <summary>Per-request timeout. Default 60 seconds.</summary>
    public TimeSpan? Timeout { get; set; }
    /// <summary>Retries on network errors, 429 and 5xx. Default 3.</summary>
    public int? MaxRetries { get; set; }
    public string? UserAgent { get; set; }
    /// <summary>Bring your own HttpClient (for IHttpClientFactory). The SDK will not dispose it.</summary>
    public HttpClient? HttpClient { get; set; }
}

public sealed class WaitOptions
{
    /// <summary>Maximum wait. Default 30 minutes.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(30);
    /// <summary>First poll interval, grows to 30 seconds. Default 5 seconds.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);
    public Action<BulkJob>? OnProgress { get; set; }
}

/// <summary>Simple routing for a verification result.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Band
{
    /// <summary>valid, alias: send.</summary>
    Safe,
    /// <summary>invalid, spamtrap, disposable, blacklisted, complainer, spambot, inbox_full: remove.</summary>
    Avoid,
    /// <summary>catchall, risky, risky_legacy, unknown, role and others: your call.</summary>
    Judgement,
}

/// <summary>Threat lists available to <see cref="SmtpingClient.CheckAsync"/>.</summary>
public static class CheckType
{
    public const string Spamtrap = "spamtrap";
    public const string Disposable = "disposable";
    public const string Spambot = "spambot";
    public const string Complainer = "complainer";

    public static readonly IReadOnlyList<string> All = new[] { Spamtrap, Disposable, Spambot, Complainer };

    internal static string Validate(string type)
    {
        var t = (type ?? "").Trim().ToLowerInvariant();
        if (!All.Contains(t)) throw new ValidationException($"Unknown check \"{type}\". Use one of: {string.Join(", ", All)}", 0, null);
        return t;
    }
}

public sealed class VerifyResult
{
    public string Email { get; set; } = "";
    /// <summary>The status as sent by the API. risky: we checked, but nothing proves that the mailbox exists or not. unknown: we could not check this time (free). New values can appear.</summary>
    public string Status { get; set; } = "";
    public string? StatusDescription { get; set; }
    public bool? IsDisposable { get; set; }
    public bool? IsFreeDomain { get; set; }
    public bool? IsRoleBasedDomain { get; set; }
    public bool? IsTypos { get; set; }
    /// <summary>"yes", "no" or "unknown": the domain's mail server accepts every address. Null when not known (old results).</summary>
    public string? CatchAllDomain { get; set; }
    /// <summary>True when the domain is catch-all and the address still got a clear verdict, valid or invalid. Null when not known (old results).</summary>
    public bool? CatchAllResolved { get; set; }

    /// <summary>The band as returned by the API. Use <see cref="Band"/>.</summary>
    [JsonPropertyName("band")]
    public string? ServerBand { get; set; }

    /// <summary>Safe, Avoid or Judgement as decided by the API, or derived from <see cref="Status"/> when the response has none.</summary>
    [JsonIgnore]
    public Band Band => ServerBand switch
    {
        "safe" => Band.Safe,
        "avoid" => Band.Avoid,
        "judgement" => Band.Judgement,
        _ => SmtpingClient.GetBand(Status),
    };

    /// <summary>Any other field returned by the API.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class CheckResult
{
    public string Email { get; set; } = "";
    public string Check { get; set; } = "";
    public bool Matched { get; set; }
    /// <summary>Why the address matched, for example "recycled-list". Null when not matched.</summary>
    public string? Source { get; set; }
    public long? CreditsCharged { get; set; }
    public long? RemainingCredits { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Result of <see cref="SmtpingClient.VerifyOfflineAsync"/>.</summary>
public sealed class OfflineResult
{
    [JsonPropertyName("email")]
    public string Email { get; set; } = "";
    [JsonPropertyName("domain")]
    public string? Domain { get; set; }
    /// <summary>"reject", a verdict of an earlier full verification (valid, alias, invalid, catchall, inbox_full), or "unknown".</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = "";
    /// <summary>Empty unless <see cref="Status"/> is "reject". Ordered: syntax, no_mx, spamtrap, complainer, blacklisted, spambot, disposable, typo, role.</summary>
    [JsonPropertyName("reasons")]
    public List<string> Reasons { get; set; } = new();
    /// <summary>"lists", "history" or null.</summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }
    /// <summary>Set only when <see cref="Source"/> is "history".</summary>
    [JsonPropertyName("verifiedAt")]
    public DateTimeOffset? VerifiedAt { get; set; }
    [JsonPropertyName("creditsCharged")]
    public long? CreditsCharged { get; set; }
    [JsonPropertyName("remainingCredits")]
    public long? RemainingCredits { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Result of <see cref="SmtpingClient.CheckCatchallAsync"/>.</summary>
public sealed class CatchallResult
{
    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "";
    /// <summary>Always "catchall".</summary>
    [JsonPropertyName("check")]
    public string Check { get; set; } = "";
    /// <summary>"catchall", "not_catchall" or "unknown".</summary>
    [JsonPropertyName("result")]
    public string Result { get; set; } = "";
    /// <summary>True only when <see cref="Result"/> is "catchall".</summary>
    [JsonPropertyName("matched")]
    public bool Matched { get; set; }
    /// <summary>"smtp-probe" or "cache".</summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }
    [JsonPropertyName("checkedAt")]
    public DateTimeOffset? CheckedAt { get; set; }
    [JsonPropertyName("creditsCharged")]
    public long? CreditsCharged { get; set; }
    [JsonPropertyName("remainingCredits")]
    public long? RemainingCredits { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class CheckBatchResult
{
    public string Check { get; set; } = "";
    public int Checked { get; set; }
    public int Matched { get; set; }
    public long? CreditsCharged { get; set; }
    public long? RemainingCredits { get; set; }
    public List<CheckBatchItem> Results { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class CheckBatchItem
{
    public string Email { get; set; } = "";
    public bool Matched { get; set; }
    public string? Source { get; set; }
}

public sealed class Credits
{
    public long Remaining { get; set; }
    public string? Plan { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class BulkJob
{
    public string JobId { get; set; } = "";
    /// <summary>Preparing (waiting to start), Paused, Processing, Succeeded or Failed.</summary>
    public string Status { get; set; } = "";
    /// <summary>Distinct addresses in the job. Null for older jobs.</summary>
    public int? TotalEmails { get; set; }
    /// <summary>Addresses with a verdict so far. Grows while the job runs.</summary>
    public int? ProcessedEmails { get; set; }
    /// <summary>Total minus processed, never negative, 0 once Succeeded. Null when the total is unknown.</summary>
    public int? RemainingEmails { get; set; }
    /// <summary>1 means next to start. Only set while Preparing.</summary>
    public int? QueuePosition { get; set; }
    /// <summary>True once a cancel took effect (stopping, or ended on it). False for a job that finished in full.</summary>
    public bool Cancelled { get; set; }
    /// <summary>Where the job came from: dashboard, api, mcp, n8n, apify, mailwizz, mautic, zapier, whmcs (open list).</summary>
    public string? Source { get; set; }
    /// <summary>Uploaded file name for dashboard jobs. Null for API jobs.</summary>
    public string? FileName { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>Valid addresses on catch-all domains, already part of the valid count. Null when not known (old job, or still running).</summary>
    [JsonIgnore]
    public long? CatchAllResolvedValid => SummaryCount("catchAllResolvedValid");
    /// <summary>Invalid addresses on catch-all domains, already part of the invalid count. Null when not known (old job, or still running).</summary>
    [JsonIgnore]
    public long? CatchAllResolvedInvalid => SummaryCount("catchAllResolvedInvalid");

    long? SummaryCount(string name) =>
        Extra != null && Extra.TryGetValue("summary", out var s) && s.ValueKind == JsonValueKind.Object
        && s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>One page of bulk jobs from <see cref="BulkClient.ListAsync"/>, newest first.</summary>
public sealed class BulkJobList
{
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalCount { get; set; }
    public int TotalPages { get; set; }
    public List<BulkJobListItem> Items { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A bulk job in a list. It has no summary: call <see cref="BulkClient.GetAsync"/> for that.</summary>
public sealed class BulkJobListItem
{
    public string JobId { get; set; } = "";
    /// <summary>Preparing (waiting to start), Paused, Processing, Succeeded or Failed.</summary>
    public string Status { get; set; } = "";
    /// <summary>0 to 100.</summary>
    public int? Progress { get; set; }
    public int? ProcessedEmails { get; set; }
    public int? TotalEmails { get; set; }
    public int? RemainingEmails { get; set; }
    /// <summary>1 means next to start. Only set while Preparing.</summary>
    public int? QueuePosition { get; set; }
    /// <summary>True once a cancel took effect (stopping, or ended on it). False for a job that finished in full.</summary>
    public bool Cancelled { get; set; }
    public string? Source { get; set; }
    public string? FileName { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? ErrorMessage { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Answer of <see cref="BulkClient.CancelAsync"/>.</summary>
public sealed class BulkCancelResult
{
    public string JobId { get; set; } = "";
    /// <summary>Failed for a job that never started; Preparing or Processing while a running job stops.</summary>
    public string Status { get; set; } = "";
    public bool Cancelled { get; set; }
    public string? Message { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Status filters for <see cref="BulkClient.ListAsync"/>.</summary>
public static class BulkJobStatus
{
    public const string Running = "running";
    /// <summary>Jobs waiting to start.</summary>
    public const string Preparing = "preparing";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    /// <summary>Deprecated: use <see cref="Preparing"/>. Same meaning; it sends "preparing". The string "queued" is still accepted too.</summary>
    [Obsolete("Use BulkJobStatus.Preparing. Same meaning.")]
    public const string Queued = Preparing;
}
