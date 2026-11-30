using System.Net;
using System.Net.Http;
using System.Text;

namespace AgentBar.Tests;

public class AiTests
{
    sealed class Fake(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public string? LastBody;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Last = r;
            LastBody = r.Content == null ? null : await r.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    const string Models = """
        { "data": [
          { "id": "meta/llama-free:free", "name": "Llama (free)", "context_length": 131072, "pricing": { "prompt": "0", "completion": "0" }, "supported_parameters": ["tools"] },
          { "id": "openai/gpt-x", "name": "GPT X", "context_length": 200000, "pricing": { "prompt": "0.000003", "completion": "0.000015" } },
          { "id": "router/auto", "name": "Auto", "context_length": 2000000, "pricing": { "prompt": "-1", "completion": "-1" } },
          { "id": "google/lyria:free", "name": "Lyria", "context_length": 1000, "pricing": { "prompt": "0", "completion": "0" }, "architecture": { "output_modalities": ["audio"] } }
        ] }
        """;

    [Fact]
    public void PricesAreParsedAndUnknownIsNotFree()
    {
        var m = Ai.ParseModels(Models);
        Assert.True(m.Single(x => x.Id.EndsWith(":free")).Free);
        var gpt = m.Single(x => x.Id == "openai/gpt-x");
        Assert.Equal(3, gpt.PriceIn, 6);
        Assert.Equal(15, gpt.PriceOut, 6);
        Assert.False(gpt.Free);
        Assert.False(m.Single(x => x.Id == "router/auto").Free);   // -1 = unknown, never free
        Assert.True(m.Single(x => x.Id.EndsWith(":free")).Tools);
        Assert.DoesNotContain(m, x => x.Id.StartsWith("google/lyria"));   // music, not text
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "401")]
    [InlineData(HttpStatusCode.PaymentRequired, "402")]
    [InlineData(HttpStatusCode.TooManyRequests, "429")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    public void ErrorsAreClassified(HttpStatusCode code, string expected) => Assert.Contains(expected, Ai.Classify(code, null));

    [Fact]
    public async Task ExplainSendsTheRightRequestAndNeverTheKeyInErrors()
    {
        const string key = "sk-or-v1-0123456789abcdefSECRETabcd";
        var ok = new Fake(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Close it."},"finish_reason":"stop"}],"usage":{"prompt_tokens":50,"completion_tokens":5,"cost":0.0001}}""");
        var r = await new Ai(ok).Explain(key, "openai/gpt-x", "{}");
        Assert.True(r.Ok);
        Assert.Equal("Close it.", r.Text);
        Assert.Equal(0.0001, r.Cost);
        Assert.Contains("\"data_collection\":\"deny\"", ok.LastBody);
        Assert.Equal("Bearer", ok.Last!.Headers.Authorization!.Scheme);

        var bad = await new Ai(new Fake(HttpStatusCode.Unauthorized, "{}")).Explain(key, "m", "{}");
        Assert.False(bad.Ok);
        Assert.DoesNotContain("SECRET", bad.Text);
    }

    [Fact]
    public void SummaryCarriesNoPathsOrCommandLines()
    {
        var s = new SessionView("k", "claude-code", "Claude Code", AgentKind.Agent, false, 42, DateTime.UtcNow.AddHours(-1),
            @"~\AppData\Roaming\npm\claude.exe", 0.2, 900L << 20, 0,
            [new ProcessView(42, 1, 1, "claude.exe", 0, 1, 1, false), new ProcessView(43, 42, 2, "node.exe", 0, 1, 1, false)],
            [new PortView("tcp", "127.0.0.1", 5173, AddressClass.Loopback, 43)], "TermFlow");
        var json = Ai.Summary(s, TimeSpan.FromMinutes(40), [("○ Idle · 40 min", Severity.Info), ("📁 secret-project", Severity.Info)]);
        Assert.DoesNotContain("AppData", json);
        Assert.DoesNotContain("secret-project", json);   // project names stay local
        Assert.Contains("5173", json);
        Assert.Contains("claude.exe x1", json);
    }

    [Fact]
    public void KeyIsMaskedAndDpapiRoundTrips()
    {
        Assert.Equal("sk-or-...abcd", AiKey.Mask("sk-or-v1-0123456789abcdefabcd"));
        Assert.Equal("-", AiKey.Mask(null));
        var data = Encoding.UTF8.GetBytes("sk-or-v1-test");
        var sealedBytes = Dpapi.Protect(data);
        Assert.NotEqual(data, sealedBytes);
        Assert.Equal(data, Dpapi.Unprotect(sealedBytes));
    }
}
