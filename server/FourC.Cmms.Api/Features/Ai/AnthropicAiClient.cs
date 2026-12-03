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
/// </summary>
public sealed class AnthropicAiClient(IOptions<AiOptions> options) : IAiClient
{
    private readonly Lazy<AnthropicClient> _client = new(() => new AnthropicClient
    {
        ApiKey = options.Value.ApiKey ?? "",
        MaxRetries = 1,
        Timeout = TimeSpan.FromSeconds(Math.Max(1, options.Value.TimeoutSeconds)),
    });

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

    /// <summary>The user message: the prompt string, or (with photos) the images in list order followed by one text block.</summary>
    private static BetaUserMessageParam UserMessage(AiAsk ask)
    {
        if (ask.Images is not { Count: > 0 } images) return new BetaUserMessageParam { Content = ask.Prompt };
        var blocks = new List<BetaContentBlockParam>();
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

    public async Task<AiReply> AskAsync(AiAsk ask, CancellationToken ct)
    {
        if (!Configured) throw new AiUnavailableException("AI isn't set up on this server.");
        BetaMessage m;
        try { m = await _client.Value.Beta.Messages.Create(BuildRequest(ask, options.Value), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (IsRefusedRequest(e)) { throw new AiRequestRefusedException("Claude's API refused the request.", e); }
        catch (Exception e) when (e is not AiUnavailableException) { throw new AiUnavailableException("Claude didn't answer.", e); }

        var refused = m.StopReason is { } sr && sr.Raw() == "refusal";
        var json = refused ? null : m.Content.Select(b => b.TryPickText(out var t) ? t.Text : null).FirstOrDefault(t => t is not null);
        var u = m.Usage;
        return new AiReply(refused, json, m.Model.Raw(), (int)u.InputTokens, (int)u.OutputTokens, (int)(u.CacheReadInputTokens ?? 0), (int)(u.CacheCreationInputTokens ?? 0));
    }
}
