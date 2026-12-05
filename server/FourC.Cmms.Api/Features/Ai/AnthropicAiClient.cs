using System.Collections.Concurrent;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Ai;

/// <summary>
/// Claude through the official Anthropic SDK (0.15.0). The fixed instructions and the organization's lists are cached; the answer
/// follows a JSON schema; a policy decline is re-served server-side by Anthropic's default fallback; one retry at most and a time
/// limit per call. Opus 5.5 always thinks, so no thinking setting is sent; effort sets how deep.
/// 0.39.0: a long ask (<see cref="AiAsk.Timeout"/> set: an FMEA draft, a manual reading) is streamed and gathered into the final message, with no
/// SDK retry (the worker's own waits retry) and its own time limit; every other ask keeps the non-streamed call, 45 s and one retry.
/// </summary>
public sealed class AnthropicAiClient(IOptions<AiOptions> options) : IAiClient
{
    private readonly Lazy<AnthropicClient> _client = new(() => NewClient(options.Value, NormalLimits(options.Value)));

    /// <summary>One SDK client per long-ask limit (today one: 600 s, for drafts and manual readings), so long asks don't each open their own connections.</summary>
    private readonly ConcurrentDictionary<TimeSpan, AnthropicClient> _longClients = new();

    private static AnthropicClient NewClient(AiOptions o, (int MaxRetries, TimeSpan Timeout) limits) => new()
    {
        ApiKey = o.ApiKey ?? "",
        MaxRetries = limits.MaxRetries,
        Timeout = limits.Timeout,
    };

    /// <summary>
    /// The SDK's retries and time limit for <paramref name="ask"/> (0.39.0): one retry within the server's <see cref="AiOptions.TimeoutSeconds"/>
    /// normally; none, within the ask's own <see cref="AiAsk.Timeout"/>, for a long ask.
    /// </summary>
    public static (int MaxRetries, TimeSpan Timeout) RequestLimits(AiAsk ask, AiOptions o) => ask.Timeout is { } t ? (0, t) : NormalLimits(o);

    private static (int MaxRetries, TimeSpan Timeout) NormalLimits(AiOptions o) => (1, TimeSpan.FromSeconds(Math.Max(1, o.TimeoutSeconds)));

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    /// <summary>The request for <paramref name="ask"/> (kept separate so its shape can be checked without calling Claude).</summary>
    public static MessageCreateParams BuildRequest(AiAsk ask, AiOptions o) => new()
    {
        Model = o.Model,
        MaxTokens = ask.MaxTokens,
        System = new List<BetaTextBlockParam>
        {
            new() { Text = ask.Instructions },
            new() { Text = ask.SharedContext, CacheControl = new BetaCacheControlEphemeral() },
        },
        Messages = [UserMessage(ask)],
        OutputConfig = new BetaOutputConfig
        {
            Effort = ask.Effort == AiEffort.Low ? Effort.Low : Effort.Medium,
            Format = new BetaJsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ask.Schema.ToJsonString())! },
        },
        Fallbacks = new Default(),
        Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
    };

    /// <summary>
    /// The user message: the prompt string, or (with documents or photos) the documents (0.39.0: base64 PDFs), then the images, each in list order,
    /// followed by one text block.
    /// </summary>
    private static BetaUserMessageParam UserMessage(AiAsk ask)
    {
        var documents = ask.Documents ?? [];
        var images = ask.Images ?? [];
        if (documents.Count == 0 && images.Count == 0) return new BetaUserMessageParam { Content = ask.Prompt };
        var blocks = new List<BetaContentBlockParam>();
        foreach (var document in documents)
        {
            if (!string.Equals(document.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Unsupported document type for Claude: " + document.MediaType, nameof(ask));
            blocks.Add(new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(document.Data) } });
        }
        foreach (var image in images)
            blocks.Add(new BetaImageBlockParam
            {
                Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(image.Data), MediaType = ImageMediaType(image.MediaType) },
            });
        blocks.Add(new BetaTextBlockParam { Text = ask.Prompt });
        return new BetaUserMessageParam { Content = blocks };
    }

    private static MediaType ImageMediaType(string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "image/jpeg" => MediaType.ImageJpeg,
        "image/png" => MediaType.ImagePng,
        "image/webp" => MediaType.ImageWebP,
        _ => throw new ArgumentException("Unsupported image type for Claude: " + mediaType, nameof(mediaType)),
    };

    /// <summary>
    /// Claude's API answered with a 4xx other than 408 and 429 (0.32.0): the request itself was refused (an image over the size limit, a request too
    /// large, a bad key) and would be again. Time-outs, too many requests, 5xx, overload and network errors may pass on another try.
    /// </summary>
    public static bool IsRefusedRequest(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
            if (x is AnthropicApiException api) return (int)api.StatusCode is >= 400 and < 500 and not 408 and not 429;
        return false;
    }

    /// <summary>
    /// The API's HTTP status and error message behind <paramref name="e"/> (0.39.0), from the first <see cref="AnthropicApiException"/> among it and its
    /// inner exceptions; null when there is none (network, time-out).
    /// </summary>
    public static (int Status, string Message)? ApiError(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
            if (x is AnthropicApiException api) return ((int)api.StatusCode, ApiMessage(api.Message, api.ResponseBody));
        return null;
    }

    /// <summary>
    /// The API's error text (0.39.0): the response body's <c>error.message</c> when it has one (the SDK's own message may be only "Bad Request"),
    /// otherwise the exception's message; at most 1,000 characters.
    /// </summary>
    public static string ApiMessage(string? exceptionMessage, string? body)
    {
        string? text = null;
        if (!string.IsNullOrWhiteSpace(body))
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error)
                    && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                    text = message.GetString();
            }
            catch (JsonException) { }
        text = string.IsNullOrWhiteSpace(text) ? exceptionMessage ?? "" : text;
        return text.Length > 1000 ? text[..1000] : text;
    }

    public async Task<AiReply> AskAsync(AiAsk ask, CancellationToken ct)
    {
        if (!Configured) throw new AiUnavailableException("AI isn't set up on this server.");
        BetaMessage m;
        try
        {
            var request = BuildRequest(ask, options.Value);
            m = ask.Timeout is { } limit
                ? await _longClients.GetOrAdd(limit, _ => NewClient(options.Value, RequestLimits(ask, options.Value))).Beta.Messages.CreateStreaming(request, ct).Aggregate()
                : await _client.Value.Beta.Messages.Create(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (IsRefusedRequest(e))
        {
            var api = ApiError(e);
            throw new AiRequestRefusedException("Claude's API refused the request.", e, api?.Status, api?.Message);
        }
        catch (Exception e) when (e is not AiUnavailableException) { throw new AiUnavailableException("Claude didn't answer.", e); }
        return ReplyOf(m);
    }

    /// <summary>The reply for Claude's final message: refused (stop reason <c>refusal</c>) and cut off (0.39.0, <c>max_tokens</c>) carry no JSON.</summary>
    private static AiReply ReplyOf(BetaMessage m)
    {
        var stop = m.StopReason is { } sr ? sr.Raw() : null;
        var refused = stop == "refusal";
        var cutOff = stop == "max_tokens";
        var json = refused || cutOff ? null : m.Content.Select(b => b.TryPickText(out var t) ? t.Text : null).FirstOrDefault(t => t is not null);
        var u = m.Usage;
        return new AiReply(refused, json, m.Model.Raw(), (int)u.InputTokens, (int)u.OutputTokens, (int)(u.CacheReadInputTokens ?? 0), (int)(u.CacheCreationInputTokens ?? 0),
            cutOff);
    }
}
