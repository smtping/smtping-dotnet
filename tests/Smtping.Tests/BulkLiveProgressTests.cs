using System.Net;
using System.Text;
using Smtping;
using Xunit;

public class BulkLiveProgressTests
{
    sealed class FakeHandler : HttpMessageHandler
    {
        readonly string _response;
        public readonly List<(HttpMethod Method, string Url, string Body)> Calls = new();
        public FakeHandler(string response) => _response = response;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method, request.RequestUri!.ToString(), body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_response, Encoding.UTF8, "application/json") };
        }
    }

    static (SmtpingClient, FakeHandler) Client(string response)
    {
        var h = new FakeHandler(response);
        var c = new SmtpingClient(new SmtpingOptions { ApiKey = "sk_test", BaseUrl = "https://api.test/api/v1", HttpClient = new HttpClient(h), MaxRetries = 0 });
        return (c, h);
    }

    const string Page = """
        {"page":2,"pageSize":10,"totalCount":12,"totalPages":2,"items":[
          {"jobId":"job-1","status":"Processing","progress":40,"processedEmails":400,"totalEmails":1000,"remainingEmails":600,
           "queuePosition":null,"source":"mcp","fileName":null,"createdAt":"2026-12-10T09:00:00Z","startedAt":"2026-12-10T09:00:05Z",
           "finishedAt":null,"errorMessage":null},
          {"jobId":"job-2","status":"Preparing","progress":0,"processedEmails":0,"totalEmails":50,"remainingEmails":50,
           "queuePosition":1,"source":"dashboard","fileName":"leads.csv","createdAt":"2026-12-10T09:01:00Z","startedAt":null,
           "finishedAt":null,"errorMessage":null}
        ]}
        """;

    const string Processing = """
        {"jobId":"job-1","status":"Processing","progress":40,"processedEmails":400,"totalEmails":1000,"remainingEmails":600,
         "queuePosition":null,"source":"mcp","fileName":null,
         "summary":{"valid":300,"invalid":50,"risky":50,"unknown":0,"avoid":50,"safe":300,"judgement":50,"riskyBreakdown":{"catchall":40,"riskyVerdict":10}},
         "createdAt":"2026-12-10T09:00:00Z","startedAt":"2026-12-10T09:00:05Z","finishedAt":null,"errorMessage":null}
        """;

    const string OlderJob = """
        {"jobId":"job-old","status":"Succeeded","progress":100,"processedEmails":10,"errorMessage":null}
        """;

    [Fact]
    public async Task List_sends_status_page_and_pageSize()
    {
        var (c, h) = Client(Page);
        await c.ListBulkJobsAsync(BulkJobStatus.Running, page: 2, pageSize: 10);
        var call = Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Get, call.Method);
        Assert.Equal("https://api.test/api/v1/verify/bulk?status=running&page=2&pageSize=10", call.Url);
        Assert.Equal("", call.Body);
    }

    [Theory]
    [InlineData("""{"email":"a@example.com","status":"risky","band":"judgement"}""", "risky", Band.Judgement)]
    [InlineData("""{"email":"a@example.com","status":"risky"}""", "risky", Band.Judgement)]
    [InlineData("""{"email":"a@example.com","status":"risky_legacy"}""", "risky_legacy", Band.Judgement)]
    [InlineData("""{"email":"a@example.com","status":"a_future_status"}""", "a_future_status", Band.Judgement)]
    [InlineData("""{"email":"a@example.com","status":"valid_catchall","band":"safe"}""", "valid_catchall", Band.Safe)] // retired, still in old lists
    [InlineData("""{"email":"a@example.com","status":"valid_catchall"}""", "valid_catchall", Band.Safe)]
    [InlineData("""{"email":"a@example.com","status":"valid_catchall","band":"judgement"}""", "valid_catchall", Band.Judgement)]
    public async Task Verify_keeps_the_status_and_gives_a_band(string response, string status, Band band)
    {
        var (c, _) = Client(response);
        var r = await c.VerifyAsync("a@example.com");
        Assert.Equal(status, r.Status);
        Assert.Equal(band, r.Band);
    }

    [Theory]
    [InlineData("""{"status":"valid","catchAllDomain":"yes","catchAllResolved":true}""", "yes", true)]
    [InlineData("""{"status":"valid","catchAllDomain":"no","catchAllResolved":false}""", "no", false)]
    [InlineData("""{"status":"valid","catchAllDomain":null,"catchAllResolved":null}""", null, null)]
    [InlineData("""{"status":"valid"}""", null, null)]
    public async Task Catch_all_facts_stay_null_when_not_known(string response, string? domain, bool? resolved)
    {
        var (c, _) = Client(response);
        var r = await c.VerifyAsync("a@example.com");
        Assert.Equal(domain, r.CatchAllDomain);
        Assert.Equal(resolved, r.CatchAllResolved);
    }

    [Theory]
    [InlineData("""{"status":"Succeeded","summary":{"valid":300,"catchAllResolvedValid":168,"catchAllResolvedInvalid":0}}""", 168L, 0L)]
    [InlineData("""{"status":"Processing","summary":{"valid":300,"catchAllResolvedValid":null}}""", null, null)]
    [InlineData("""{"status":"Preparing","summary":null}""", null, null)]
    [InlineData("""{"status":"Preparing"}""", null, null)]
    public async Task Catch_all_resolved_counts_stay_null_when_not_known(string response, long? valid, long? invalid)
    {
        var (c, _) = Client(response);
        var j = await c.Bulk.GetAsync("job-1");
        Assert.Equal(valid, j.CatchAllResolvedValid);
        Assert.Equal(invalid, j.CatchAllResolvedInvalid);
    }

    [Fact]
    public async Task Summary_keeps_the_risky_total_and_the_risky_verdict_apart()
    {
        var (c, _) = Client(Processing);
        var summary = (await c.Bulk.GetAsync("job-1")).Extra!["summary"];
        Assert.Equal(50, summary.GetProperty("risky").GetInt32());
        Assert.Equal(10, summary.GetProperty("riskyBreakdown").GetProperty("riskyVerdict").GetInt32());
    }

    [Fact]
    public async Task List_sends_preparing()
    {
        var (c, h) = Client(Page);
        await c.ListBulkJobsAsync(BulkJobStatus.Preparing);
#pragma warning disable CS0618 // the old Queued constant must keep working
        await c.ListBulkJobsAsync(BulkJobStatus.Queued);
#pragma warning restore CS0618
        Assert.All(h.Calls, call => Assert.Equal("https://api.test/api/v1/verify/bulk?status=preparing&page=1&pageSize=20", call.Url));
        Assert.Equal(2, h.Calls.Count);
    }

    [Fact]
    public async Task List_still_accepts_the_old_queued_value()
    {
        var (c, h) = Client(Page);
        await c.Bulk.ListAsync("queued");
        Assert.Equal("https://api.test/api/v1/verify/bulk?status=queued&page=1&pageSize=20", Assert.Single(h.Calls).Url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task List_omits_status_when_not_given(string? status)
    {
        var (c, h) = Client(Page);
        await c.Bulk.ListAsync(status);
        Assert.Equal("https://api.test/api/v1/verify/bulk?page=1&pageSize=20", Assert.Single(h.Calls).Url);
    }

    [Fact]
    public async Task List_defaults()
    {
        var (c, h) = Client(Page);
        await c.ListBulkJobsAsync();
        Assert.Equal("https://api.test/api/v1/verify/bulk?page=1&pageSize=20", Assert.Single(h.Calls).Url);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task List_bad_paging_throws_without_http(int page, int pageSize)
    {
        var (c, h) = Client(Page);
        var ex = Assert.Throws<ValidationException>(() => { _ = c.ListBulkJobsAsync(null, page, pageSize); });
        Assert.Equal(0, ex.Status);
        await Task.Yield();
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task List_page_deserializes()
    {
        var (c, _) = Client(Page);
        var p = await c.ListBulkJobsAsync();
        Assert.Equal(2, p.Page);
        Assert.Equal(10, p.PageSize);
        Assert.Equal(12, p.TotalCount);
        Assert.Equal(2, p.TotalPages);
        Assert.Equal(2, p.Items.Count);

        var run = p.Items[0];
        Assert.Equal("job-1", run.JobId);
        Assert.Equal("Processing", run.Status);
        Assert.Equal(40, run.Progress);
        Assert.Equal(400, run.ProcessedEmails);
        Assert.Equal(1000, run.TotalEmails);
        Assert.Equal(600, run.RemainingEmails);
        Assert.Null(run.QueuePosition);
        Assert.Equal("mcp", run.Source);
        Assert.Null(run.FileName);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero), run.CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 0, 5, TimeSpan.Zero), run.StartedAt);
        Assert.Null(run.FinishedAt);
        Assert.Null(run.ErrorMessage);
        Assert.True(run.Extra == null || run.Extra.Count == 0);

        var queued = p.Items[1];
        Assert.Equal("Preparing", queued.Status);
        Assert.Equal(1, queued.QueuePosition);
        Assert.Equal("dashboard", queued.Source);
        Assert.Equal("leads.csv", queued.FileName);
        Assert.Null(queued.StartedAt);
    }

    [Fact]
    public async Task Status_has_new_fields_and_summary_so_far()
    {
        var (c, h) = Client(Processing);
        var j = await c.Bulk.GetAsync("job-1");
        Assert.Equal("https://api.test/api/v1/verify/bulk/job-1", Assert.Single(h.Calls).Url);
        Assert.Equal("Processing", j.Status);
        Assert.Equal(400, j.ProcessedEmails);
        Assert.Equal(1000, j.TotalEmails);
        Assert.Equal(600, j.RemainingEmails);
        Assert.Null(j.QueuePosition);
        Assert.Equal("mcp", j.Source);
        Assert.Null(j.FileName);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 0, 5, TimeSpan.Zero), j.StartedAt);
        Assert.NotNull(j.Extra);
        Assert.Equal(300, j.Extra!["summary"].GetProperty("valid").GetInt32());
    }

    [Fact]
    public async Task Status_older_job_leaves_new_fields_null()
    {
        var (c, _) = Client(OlderJob);
        var j = await c.Bulk.GetAsync("job-old");
        Assert.Equal("Succeeded", j.Status);
        Assert.Null(j.TotalEmails);
        Assert.Null(j.RemainingEmails);
        Assert.Null(j.QueuePosition);
        Assert.Null(j.Source);
        Assert.Null(j.FileName);
        Assert.Null(j.StartedAt);
    }
}
