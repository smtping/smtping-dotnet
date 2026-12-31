using System.Net;
using System.Net.Sockets;
using System.Text;
using Smtping;
using Xunit;

/// <summary>A list is created, and a check charged, once at most: the fake API counts what it receives.</summary>
public class NoDoubleTests
{
    sealed class FakeApi : HttpMessageHandler
    {
        readonly Func<HttpResponseMessage> _answer;
        public int Calls;
        public FakeApi(Func<HttpResponseMessage> answer) => _answer = answer;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(_answer());
        }
    }

    static async Task<int> Sent(string how, Func<SmtpingClient, Task> call)
    {
        var api = new FakeApi(() => how switch
        {
            "timeout" => throw new TaskCanceledException(),
            "cut" => throw new HttpRequestException("reset", new IOException("reset", new SocketException(10054))),
            "refused" => throw new HttpRequestException("refused", new SocketException(10061)),
            _ => new HttpResponseMessage((HttpStatusCode)int.Parse(how)) { Content = new StringContent("{\"error\":\"x\"}", Encoding.UTF8, "application/json") },
        });
        var c = new SmtpingClient(new SmtpingOptions { ApiKey = "sk_test", BaseUrl = "https://api.test/api/v1", HttpClient = new HttpClient(api), MaxRetries = 1 });
        await Assert.ThrowsAnyAsync<SmtpingException>(() => call(c));
        return api.Calls;
    }

    [Theory]
    [InlineData("timeout")] [InlineData("cut")] [InlineData("500")] [InlineData("502")] [InlineData("504")]
    public async Task Nothing_is_sent_twice_after_a_lost_answer(string how)
    {
        var counts = await Task.WhenAll(
            Sent(how, c => c.Bulk.CreateAsync(new[] { "ann@example.com" })),
            Sent(how, c => c.VerifyAsync("ann@example.com")),
            Sent(how, c => c.Bulk.GetAsync("j")));
        Assert.Equal(new[] { 1, 1, 2 }, counts);
    }

    [Theory]
    [InlineData("refused")] [InlineData("429")] [InlineData("503")]
    public async Task It_is_sent_again_when_nothing_was_done(string how) =>
        Assert.Equal(2, await Sent(how, c => c.Bulk.CreateAsync(new[] { "ann@example.com" })));
}
