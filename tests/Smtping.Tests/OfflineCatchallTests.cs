using System.Net;
using System.Text;
using System.Text.Json;
using Smtping;
using Xunit;

public class OfflineCatchallTests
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

    static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    const string OfflineReject = """
        {"email":"jane@example.com","domain":"example.com","status":"reject","reasons":["spamtrap","role"],"source":"lists","verifiedAt":null,"creditsCharged":1,"remainingCredits":99}
        """;

    const string OfflineHistory = """
        {"email":"bob@example.com","domain":"example.com","status":"valid","reasons":[],"source":"history","verifiedAt":"2026-11-30T10:15:00Z","creditsCharged":1,"remainingCredits":98}
        """;

    const string OfflineUnknown = """
        {"email":"x@example.org","domain":"example.org","status":"unknown","reasons":[],"source":null,"verifiedAt":null,"creditsCharged":0,"remainingCredits":98}
        """;

    const string Catchall = """
        {"domain":"example.com","check":"catchall","result":"catchall","matched":true,"source":"smtp-probe","checkedAt":"2026-12-09T08:00:00+00:00","creditsCharged":1,"remainingCredits":97}
        """;

    [Fact]
    public async Task VerifyOffline_posts_trimmed_email()
    {
        var (c, h) = Client(OfflineReject);
        await c.VerifyOfflineAsync("  jane@example.com ");
        var call = Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://api.test/api/v1/verify/offline", call.Url);
        var b = Body(call.Body);
        Assert.Equal("jane@example.com", b.GetProperty("email").GetString());
        Assert.Single(b.EnumerateObject());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task VerifyOffline_empty_throws_without_http(string? email)
    {
        var (c, h) = Client(OfflineReject);
        var ex = Assert.Throws<ValidationException>(() => { _ = c.VerifyOfflineAsync(email!); });
        Assert.Equal(0, ex.Status);
        await Task.Yield();
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task VerifyOffline_reject_fields_unchanged()
    {
        var (c, _) = Client(OfflineReject);
        var r = await c.VerifyOfflineAsync("jane@example.com");
        Assert.Equal("jane@example.com", r.Email);
        Assert.Equal("example.com", r.Domain);
        Assert.Equal("reject", r.Status);
        Assert.Equal(new[] { "spamtrap", "role" }, r.Reasons);
        Assert.Equal("lists", r.Source);
        Assert.Null(r.VerifiedAt);
        Assert.Equal(1, r.CreditsCharged);
        Assert.Equal(99, r.RemainingCredits);
        Assert.True(r.Extra == null || r.Extra.Count == 0);
    }

    [Fact]
    public async Task VerifyOffline_history_has_verifiedAt()
    {
        var (c, _) = Client(OfflineHistory);
        var r = await c.VerifyOfflineAsync("bob@example.com");
        Assert.Equal("valid", r.Status);
        Assert.Empty(r.Reasons);
        Assert.Equal("history", r.Source);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 10, 15, 0, TimeSpan.Zero), r.VerifiedAt);
    }

    [Fact]
    public async Task VerifyOffline_unknown_has_null_source()
    {
        var (c, _) = Client(OfflineUnknown);
        var r = await c.VerifyOfflineAsync("x@example.org");
        Assert.Equal("unknown", r.Status);
        Assert.Null(r.Source);
        Assert.Null(r.VerifiedAt);
        Assert.Equal(0, r.CreditsCharged);
    }

    [Fact]
    public async Task Catchall_domain_sends_domain()
    {
        var (c, h) = Client(Catchall);
        await c.CheckCatchallAsync(" example.com ");
        var call = Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://api.test/api/v1/checks/catchall", call.Url);
        var b = Body(call.Body);
        Assert.Equal("example.com", b.GetProperty("domain").GetString());
        Assert.False(b.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task Catchall_email_sends_email()
    {
        var (c, h) = Client(Catchall);
        await c.CheckCatchallAsync("jane@example.com");
        var b = Body(Assert.Single(h.Calls).Body);
        Assert.Equal("jane@example.com", b.GetProperty("email").GetString());
        Assert.False(b.TryGetProperty("domain", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task Catchall_empty_throws_without_http(string? value)
    {
        var (c, h) = Client(Catchall);
        Assert.Throws<ValidationException>(() => { _ = c.CheckCatchallAsync(value!); });
        await Task.Yield();
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task Catchall_fields_unchanged()
    {
        var (c, _) = Client(Catchall);
        var r = await c.CheckCatchallAsync("example.com");
        Assert.Equal("example.com", r.Domain);
        Assert.Equal("catchall", r.Check);
        Assert.Equal("catchall", r.Result);
        Assert.True(r.Matched);
        Assert.Equal("smtp-probe", r.Source);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero), r.CheckedAt);
        Assert.Equal(1, r.CreditsCharged);
        Assert.Equal(97, r.RemainingCredits);
        Assert.True(r.Extra == null || r.Extra.Count == 0);
    }

    [Fact]
    public async Task Catchall_null_checkedAt()
    {
        var (c, _) = Client("""{"domain":"example.org","check":"catchall","result":"unknown","matched":false,"source":"cache","checkedAt":null,"creditsCharged":0,"remainingCredits":97}""");
        var r = await c.CheckCatchallAsync("example.org");
        Assert.Equal("unknown", r.Result);
        Assert.False(r.Matched);
        Assert.Null(r.CheckedAt);
        Assert.Equal(0, r.CreditsCharged);
    }

    [Fact]
    public void Results_have_no_band()
    {
        Assert.Null(typeof(OfflineResult).GetProperty("Band"));
        Assert.Null(typeof(CatchallResult).GetProperty("Band"));
    }

    [Fact]
    public void Version_is_1_3_0()
    {
        Assert.Equal("1.3.0", SmtpingClient.Version);
    }
}
