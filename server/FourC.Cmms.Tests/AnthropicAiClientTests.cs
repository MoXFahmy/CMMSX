using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic.Exceptions;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Core.Ai;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Tests;

/// <summary>The real Claude client (0.15.0): configured only with a key; the request it builds (never sent in tests).</summary>
public class AnthropicAiClientTests
{
    private static AiAsk Ask() => new(AiFeature.Report, "Fixed instructions", "SYX — Leaking", "Work order WO-1 notes",
        AiText.Obj(("workDone", AiText.Str())), AiEffort.Low, 4000);

    [Fact]
    public void Not_configured_without_key()
    {
        Assert.False(new AnthropicAiClient(Options.Create(new AiOptions())).Configured);
        Assert.False(new AnthropicAiClient(Options.Create(new AiOptions { ApiKey = "  " })).Configured);
        Assert.True(new AnthropicAiClient(Options.Create(new AiOptions { ApiKey = "x" })).Configured);
    }

    [Fact]
    public void Request_caches_shared_context_and_uses_settings()
    {
        var p = AnthropicAiClient.BuildRequest(Ask(), new AiOptions { Model = "claude-opus-5-5" });
        // The wire shape, as the API receives it.
        var wire = JsonNode.Parse(JsonSerializer.Serialize(p.RawBodyData))!.AsObject();
        Assert.Equal("claude-opus-5-5", wire["model"]!.GetValue<string>());
        Assert.Equal(4000, wire["max_tokens"]!.GetValue<int>());
        var system = wire["system"]!.AsArray();
        Assert.Equal(2, system.Count);
        Assert.Equal("Fixed instructions", system[0]!["text"]!.GetValue<string>());
        Assert.Null(system[0]!["cache_control"]);
        Assert.Equal("SYX — Leaking", system[1]!["text"]!.GetValue<string>());
        Assert.Equal("ephemeral", system[1]!["cache_control"]!["type"]!.GetValue<string>());
        var message = Assert.Single(wire["messages"]!.AsArray())!;
        Assert.Equal("user", message["role"]!.GetValue<string>());
        Assert.Contains("Work order WO-1 notes", message["content"]!.ToJsonString());
        Assert.Equal("json_schema", wire["output_config"]!["format"]!["type"]!.GetValue<string>());
        Assert.Equal("low", wire["output_config"]!["effort"]!.GetValue<string>());
        Assert.Equal("default", wire["fallbacks"]!.GetValue<string>());
        Assert.Null(wire["thinking"]);
        Assert.Contains("server-side-fallback-2026-07-01", p.Betas!.Select(b => b.Raw()));
    }

    [Fact]
    public void BuildRequest_puts_images_before_the_text()
    {
        byte[] jpeg = [1, 2, 3, 4], png = [9, 8, 7];
        var ask = Ask() with { Images = [new AiImage(jpeg, "image/jpeg"), new AiImage(png, "image/png")] };
        var wire = JsonNode.Parse(JsonSerializer.Serialize(AnthropicAiClient.BuildRequest(ask, new AiOptions { Model = "claude-opus-5-5" }).RawBodyData))!.AsObject();
        var content = Assert.Single(wire["messages"]!.AsArray())!["content"]!.AsArray();
        Assert.Equal(3, content.Count);
        Assert.Equal("image", content[0]!["type"]!.GetValue<string>());
        Assert.Equal("base64", content[0]!["source"]!["type"]!.GetValue<string>());
        Assert.Equal("image/jpeg", content[0]!["source"]!["media_type"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(jpeg), content[0]!["source"]!["data"]!.GetValue<string>());
        Assert.Equal("image", content[1]!["type"]!.GetValue<string>());
        Assert.Equal("image/png", content[1]!["source"]!["media_type"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(png), content[1]!["source"]!["data"]!.GetValue<string>());
        Assert.Equal("text", content[2]!["type"]!.GetValue<string>());
        Assert.Equal(ask.Prompt, content[2]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void BuildRequest_without_images_is_unchanged()
    {
        foreach (var ask in new[] { Ask(), Ask() with { Images = null }, Ask() with { Images = [] } })
        {
            var wire = JsonNode.Parse(JsonSerializer.Serialize(AnthropicAiClient.BuildRequest(ask, new AiOptions { Model = "claude-opus-5-5" }).RawBodyData))!.AsObject();
            var message = Assert.Single(wire["messages"]!.AsArray())!;
            Assert.Equal(ask.Prompt, message["content"]!.GetValue<string>());
        }
    }

    /// <summary>
    /// CloudFront gives the server 60 seconds (OriginReadTimeout); the AI call must end well before, after the history and lock
    /// queries, so the person gets "didn't answer, try again" instead of a bare 504 and no counted answer is lost.
    /// </summary>
    [Fact]
    public void Time_limit_fits_under_the_CloudFront_origin_timeout()
    {
        Assert.InRange(new AiOptions().TimeoutSeconds, 1, 45);
    }

    /// <summary>
    /// 0.32.0: a 4xx other than 408 and 429 means the API refused the request itself (an image over its size limit, a request too large, a bad key):
    /// the same request would be refused again. Time-outs, too many requests, 5xx, overload and network errors may pass on another try.
    /// </summary>
    [Fact]
    public void Only_a_4xx_other_than_408_and_429_is_a_refused_request()
    {
        static Exception Api(HttpStatusCode status) => AnthropicExceptionFactory.CreateApiException(status, "{}");

        foreach (var status in new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound,
                     HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.UnprocessableEntity })
            Assert.True(AnthropicAiClient.IsRefusedRequest(Api(status)), status.ToString());
        foreach (var status in new[] { HttpStatusCode.RequestTimeout, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError,
                     HttpStatusCode.ServiceUnavailable, (HttpStatusCode)529 })
            Assert.False(AnthropicAiClient.IsRefusedRequest(Api(status)), status.ToString());

        Assert.True(AnthropicAiClient.IsRefusedRequest(new InvalidOperationException("wrapped", Api(HttpStatusCode.BadRequest))));
        Assert.False(AnthropicAiClient.IsRefusedRequest(new HttpRequestException("network")));
        Assert.False(AnthropicAiClient.IsRefusedRequest(new TimeoutException()));
        Assert.False(AnthropicAiClient.IsRefusedRequest(new AiUnavailableException("no answer")));
    }

    /// <summary>0.39.0: a manual goes to Claude as a base64 PDF document block, before any photos and before the prompt text.</summary>
    [Fact]
    public void BuildRequest_puts_documents_first_then_images_then_text()
    {
        byte[] pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 1, 2, 3], jpeg = [1, 2, 3, 4];
        var ask = Ask() with { Documents = [new AiDocument(pdf, "application/pdf")], Images = [new AiImage(jpeg, "image/jpeg")] };
        var wire = JsonNode.Parse(JsonSerializer.Serialize(AnthropicAiClient.BuildRequest(ask, new AiOptions { Model = "claude-opus-5-5" }).RawBodyData))!.AsObject();
        var content = Assert.Single(wire["messages"]!.AsArray())!["content"]!.AsArray();
        Assert.Equal(3, content.Count);
        Assert.Equal("document", content[0]!["type"]!.GetValue<string>());
        Assert.Equal("base64", content[0]!["source"]!["type"]!.GetValue<string>());
        Assert.Equal("application/pdf", content[0]!["source"]!["media_type"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(pdf), content[0]!["source"]!["data"]!.GetValue<string>());
        Assert.Equal("image", content[1]!["type"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(jpeg), content[1]!["source"]!["data"]!.GetValue<string>());
        Assert.Equal("text", content[^1]!["type"]!.GetValue<string>());
        Assert.Equal(ask.Prompt, content[^1]!["text"]!.GetValue<string>());

        // A document alone: the document, then the text.
        var only = JsonNode.Parse(JsonSerializer.Serialize(AnthropicAiClient.BuildRequest(ask with { Images = null }, new AiOptions()).RawBodyData))!.AsObject();
        var blocks = Assert.Single(only["messages"]!.AsArray())!["content"]!.AsArray();
        Assert.Equal(["document", "text"], blocks.Select(b => b!["type"]!.GetValue<string>()));
    }

    /// <summary>0.39.0: a PDF's bytes never reach a log line through ToString, of the document or of the question that carries it.</summary>
    [Fact]
    public void A_document_never_prints_its_bytes()
    {
        var bytes = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
        var document = new AiDocument(bytes, "application/pdf");
        var text = document.ToString();
        Assert.Contains("application/pdf", text);
        Assert.Contains("300", text);
        Assert.DoesNotContain(Convert.ToBase64String(bytes), text);
        var ask = (Ask() with { Documents = [document] }).ToString();
        Assert.DoesNotContain(Convert.ToBase64String(bytes), ask);
        Assert.DoesNotContain(string.Join(", ", bytes.Skip(1).Take(20)), ask);
    }

    /// <summary>0.39.0: every feature keeps 45 s and one SDK retry; a long ask (a draft or a manual reading) has no SDK retry and its own whole-call limit.</summary>
    [Fact]
    public void Long_asks_have_no_retry_and_their_own_time_limit()
    {
        var o = new AiOptions();
        Assert.Equal((1, TimeSpan.FromSeconds(45)), AnthropicAiClient.RequestLimits(Ask(), o));
        Assert.Equal((0, TimeSpan.FromSeconds(600)), AnthropicAiClient.RequestLimits(Ask() with { Timeout = TimeSpan.FromSeconds(600) }, o));
        Assert.Equal((0, TimeSpan.FromSeconds(180)), AnthropicAiClient.RequestLimits(Ask() with { Timeout = TimeSpan.FromSeconds(180) }, o));
    }

    /// <summary>
    /// 0.39.0: a refused request carries the API's status and message (a manual reading tells "too long" from "unreadable" by them). The SDK's own
    /// message may not hold the body's text, so the message comes from the body's <c>error.message</c> when there is one.
    /// </summary>
    [Fact]
    public void Api_error_carries_status_and_message()
    {
        const string body = "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"prompt is too long: 250000 tokens > 200000 maximum\"}}";
        var api = AnthropicExceptionFactory.CreateApiException(HttpStatusCode.BadRequest, body);
        foreach (var e in new Exception[] { api, new InvalidOperationException("wrapped", api) })
        {
            var (status, message) = Assert.NotNull(AnthropicAiClient.ApiError(e));
            Assert.Equal(400, status);
            Assert.Contains("prompt is too long", message);
        }
        Assert.Equal(413, AnthropicAiClient.ApiError(AnthropicExceptionFactory.CreateApiException(HttpStatusCode.RequestEntityTooLarge, "{}"))!.Value.Status);
        Assert.Null(AnthropicAiClient.ApiError(new HttpRequestException("network")));

        // The exception's own message only "Bad Request": the text is the body's error.message; without one, the message as it is.
        Assert.Equal("prompt is too long: 250000 tokens > 200000 maximum", AnthropicAiClient.ApiMessage("Bad Request", body));
        Assert.Equal("Bad Request", AnthropicAiClient.ApiMessage("Bad Request", "<html>bad gateway</html>"));
        Assert.Equal("Bad Request", AnthropicAiClient.ApiMessage("Bad Request", null));
    }
}
