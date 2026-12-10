using System.Net;
using System.Text;
using Smtping;
using Xunit;

public class BulkCancelTests
{
    sealed class FakeHandler : HttpMessageHandler
    {
        readonly HttpStatusCode _status;
        readonly string _response;
        public readonly List<(HttpMethod Method, string Url, string Body)> Calls = new();
        public FakeHandler(HttpStatusCode status, string response) { _status = status; _response = response; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method, request.RequestUri!.ToString(), body));
            return new HttpResponseMessage(_status) { Content = new StringContent(_response, Encoding.UTF8, "application/json") };
        }
    }

    static (SmtpingClient, FakeHandler) Client(HttpStatusCode status, string response)
    {
        var h = new FakeHandler(status, response);
        var c = new SmtpingClient(new SmtpingOptions { ApiKey = "sk_test", BaseUrl = "https://api.test/api/v1", HttpClient = new HttpClient(h), MaxRetries = 0 });
        return (c, h);
    }

    const string Accepted = """
        {"jobId":"job-1","status":"Failed","cancelled":true,"message":"Cancelled before any check. No credits were charged."}
        """;

    [Fact]
    public async Task Cancel_posts_without_body_and_parses()
    {
        var (c, h) = Client(HttpStatusCode.Accepted, Accepted);
        var r = await c.CancelBulkJobAsync("job-1");
        var call = Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://api.test/api/v1/verify/bulk/job-1/cancel", call.Url);
        Assert.Equal("", call.Body);
        Assert.Equal("job-1", r.JobId);
        Assert.Equal("Failed", r.Status);
        Assert.True(r.Cancelled);
        Assert.Equal("Cancelled before any check. No credits were charged.", r.Message);
    }

    [Fact]
    public async Task Bulk_cancel_is_the_same_call()
    {
        var (c, h) = Client(HttpStatusCode.Accepted, Accepted);
        await c.Bulk.CancelAsync("job-1");
        Assert.Equal("https://api.test/api/v1/verify/bulk/job-1/cancel", Assert.Single(h.Calls).Url);
    }

    [Fact]
    public async Task Cancel_empty_id_throws_without_http()
    {
        var (c, h) = Client(HttpStatusCode.Accepted, Accepted);
        await Assert.ThrowsAsync<ValidationException>(() => c.CancelBulkJobAsync(" "));
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task Cancel_finished_job_throws_409()
    {
        var (c, _) = Client(HttpStatusCode.Conflict, """{"code":"already_finished","error":"This job has already finished.","status":"Succeeded"}""");
        var ex = await Assert.ThrowsAsync<SmtpingException>(() => c.CancelBulkJobAsync("job-1"));
        Assert.Equal(409, ex.Status);
        Assert.Equal("This job has already finished.", ex.Message);
        Assert.Contains("already_finished", ex.Body);
    }

    [Fact]
    public async Task Cancelled_field_on_status_and_list_items()
    {
        var (c, _) = Client(HttpStatusCode.OK, """{"jobId":"job-1","status":"Processing","cancelled":true}""");
        Assert.True((await c.Bulk.GetAsync("job-1")).Cancelled);
        (c, _) = Client(HttpStatusCode.OK, """{"jobId":"job-1","status":"Succeeded"}""");
        Assert.False((await c.Bulk.GetAsync("job-1")).Cancelled);
        (c, _) = Client(HttpStatusCode.OK, """{"page":1,"pageSize":20,"totalCount":2,"totalPages":1,"items":[{"jobId":"a","status":"Succeeded","cancelled":true},{"jobId":"b","status":"Succeeded"}]}""");
        var page = await c.ListBulkJobsAsync();
        Assert.True(page.Items[0].Cancelled);
        Assert.False(page.Items[1].Cancelled);
    }
}
