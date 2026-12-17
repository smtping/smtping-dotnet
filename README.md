# SMTPing Email Verifier for .NET

Official .NET SDK for the [SMTPing](https://smtping.com) email verification API.

- .NET 8+ and .NET Standard 2.0 (.NET Framework 4.6.2+, Unity, Xamarin)
- Async methods with `CancellationToken`, typed results and exceptions
- Automatic retries on rate limits (429) and server errors (5xx)
- Bulk jobs up to 100,000 addresses, with polling built in

## Install

```bash
dotnet add package SMTPing.EmailVerifier
```

Create an API key in the [SMTPing dashboard](https://app.smtping.com). Pass it to the client or set `SMTPING_API_KEY`.

## Verify one address

```csharp
using Smtping;

using var smtping = new SmtpingClient(); // reads SMTPING_API_KEY, or new SmtpingClient("sk_live_...")

var r = await smtping.VerifyAsync("jane@example.com");
Console.WriteLine($"{r.Status} {r.Band}"); // valid Safe
```

Every result carries a `Band` for simple routing:

| Band | statuses | action |
| --- | --- | --- |
| `Safe` | valid, valid_catchall, alias | send |
| `Avoid` | invalid, spamtrap, disposable, blacklisted, complainer, spambot, inbox_full | remove |
| `Judgement` | catch_all, risky, risky_legacy, unknown, role and others | your call |

The band comes from the API. If a response has none, it is derived from the status.

Two statuses that are easy to mix up:

- `risky`: We checked this address, but nothing proves that the mailbox exists or not. Send only to people who opened or clicked recently, in small batches. Charged like every verdict. Only unknown is free.
- `unknown`: We could not check this address this time, for example because its DNS did not answer. Unknown is free: check it again later.

New statuses can be added later. One your version does not know is passed through as is, with the band of the API.

In the `summary` of a bulk job, `risky` is the total of every address that is not valid, invalid or unknown. The `risky` status alone is counted in `riskyBreakdown.riskyVerdict`, and is already part of that total: do not add the two.

## Verify a list

Small lists with parallel single calls:

```csharp
var rows = await smtping.VerifyManyAsync(new[] { "a@example.com", "b@example.com" }, concurrency: 5);
```

Large lists as one bulk job:

```csharp
var job = await smtping.Bulk.CreateAsync(emails);
var rows = await smtping.Bulk.WaitAsync(job.JobId, new WaitOptions
{
    OnProgress = s => Console.WriteLine(s.ProcessedEmails),
});

// or in one call
var all = await smtping.Bulk.RunAsync(emails);
var sendable = all.Where(x => x.Band == Band.Safe).ToList();
```

Check a job later with `Bulk.GetAsync(jobId)` and `Bulk.ResultsAsync(jobId)`.

## Bulk progress / list jobs

Find a running list without its job id, then see how far along it is:

```csharp
var page = await smtping.ListBulkJobsAsync(BulkJobStatus.Running); // or smtping.Bulk.ListAsync(...)
foreach (var j in page.Items)
    Console.WriteLine($"{j.JobId} {j.Source} {j.FileName} {j.ProcessedEmails}/{j.TotalEmails}, {j.RemainingEmails} left");

var job = await smtping.Bulk.GetAsync(page.Items[0].JobId);
Console.WriteLine($"{job.Status} {job.ProcessedEmails}/{job.TotalEmails} queue {job.QueuePosition}");
```

The list holds every job of the account, newest first, from the dashboard, the API and the integrations (`Source`).
Filter with `BulkJobStatus.Running`, `Preparing`, `Succeeded` or `Failed`, or pass no status for all.
`BulkJobStatus.Queued` (and the string `"queued"`) still work as old names for `Preparing`, but they are deprecated.
Pages start at 1, `pageSize` goes from 1 to 100 (default 20). `Page`, `TotalCount` and `TotalPages` come with every page.

A job's `Status` is `Preparing` (waiting to start), `Paused`, `Processing`, `Succeeded` or `Failed`.
`QueuePosition` is set only while a job is Preparing (1 is next to start). For a failed job, `ErrorMessage` is a plain sentence you can show to your customer. `TotalEmails` and `RemainingEmails` are null for older jobs.
While a job runs, the `summary` object in `job.Extra` holds the counts so far. List items have no summary.

## Cancel a bulk job

```csharp
var r = await client.CancelBulkJobAsync(jobId); // or client.Bulk.CancelAsync(jobId)
Console.WriteLine($"{r.Status} {r.Cancelled} {r.Message}");
```

What is spent stays spent. A job that never started closes at once with no charge. A running job delivers the addresses already checked (charged) and returns the rest as unknown (free). Calling it again gives the same answer. A job that has already finished throws `SmtpingException` with `Status` 409 (`"code":"already_finished"` in `Body`). A team member without the admin role gets `AuthenticationException` (a `SmtpingException`) with `Status` 403 (`"code":"team_role_forbidden"` in `Body`). `Bulk.GetAsync` and each item of `ListBulkJobsAsync` carry `Cancelled` (false for a job that finished in full).

## Threat list checks

```csharp
var trap = await smtping.CheckAsync(CheckType.Spamtrap, "jane@example.com");
Console.WriteLine($"{trap.Matched} {trap.Source}");
// also: CheckType.Disposable, CheckType.Spambot, CheckType.Complainer

// up to 1,000 addresses in one call
var batch = await smtping.CheckBatchAsync(CheckType.Disposable, emails);
```

## Offline check

Threat lists and earlier verdicts only, without an SMTP connection:

```csharp
var o = await smtping.VerifyOfflineAsync("jane@example.com");
Console.WriteLine($"{o.Status} {string.Join(",", o.Reasons)} {o.Source} {o.VerifiedAt}");
// reject spamtrap,role lists
```

`Status` is `reject` (with ordered `Reasons`), a verdict from an earlier full verification (`Source` is `history`, with `VerifiedAt`), or `unknown`.

Credits: 1 for a reject or a history verdict, 0 for unknown. The call needs 1 available credit.

## Catch-all check

Pass a domain, or an address (only its domain is checked):

```csharp
var c = await smtping.CheckCatchallAsync("example.com"); // or "jane@example.com"
Console.WriteLine($"{c.Result} {c.Matched} {c.Source}"); // catchall True smtp-probe
```

`Result` is `catchall`, `not_catchall` or `unknown`. `Source` is `smtp-probe` or `cache`.

Credits: 1 for a new answer, 0 when the answer comes from the cache or is unknown.

## Credits

```csharp
var credits = await smtping.CreditsAsync();
Console.WriteLine(credits.Remaining);
```

## ASP.NET Core

Register one client for the whole app, or pass your own `HttpClient`:

```csharp
builder.Services.AddSingleton(new SmtpingClient(builder.Configuration["Smtping:ApiKey"]!));

// with IHttpClientFactory
builder.Services.AddHttpClient("smtping");
builder.Services.AddSingleton(sp => new SmtpingClient(new SmtpingOptions
{
    ApiKey = builder.Configuration["Smtping:ApiKey"],
    HttpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("smtping"),
}));
```

## Errors

```csharp
try
{
    await smtping.VerifyAsync("jane@example.com");
}
catch (InsufficientCreditsException)
{
    // top up
}
catch (SmtpingException e)
{
    Console.WriteLine($"{e.Status} {e.Message}");
}
```

Classes: `SmtpingException` (base, with `Status` and `Body`), `AuthenticationException`, `InsufficientCreditsException`, `RateLimitException`, `ValidationException`, `JobFailedException`, `SmtpingTimeoutException`.

## Options

| option | default | |
| --- | --- | --- |
| `ApiKey` | `SMTPING_API_KEY` | required |
| `BaseUrl` | `https://api.smtping.com/api/v1` | |
| `Timeout` | 60 seconds | per request |
| `MaxRetries` | `3` | network errors, 429, 5xx |
| `HttpClient` | new instance | not disposed by the SDK when you pass one |

## Command line

A CLI ships with the Node package: `npx @smtping/sdk verify jane@example.com`. See the [docs](https://smtping.com/docs#sdks).

## Links

- [API documentation](https://smtping.com/docs)
- [Pricing](https://smtping.com/pricing)
- Support: support@smtping.com

MIT License
