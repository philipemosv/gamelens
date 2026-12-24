using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using GameLens.Analysis;

namespace GameLens.DeepSeek;

/// <summary>
/// Calls DeepSeek chat completions and retries until the answer parses and validates, or
/// attempts run out. Shared by the theme writer and the judge. Never retries 400/401/402/403/422.
/// Every attempt that may have been billed is added to <paramref name="spend"/> (D-048).
/// </summary>
internal sealed class DeepSeekChat(HttpClient http, DeepSeekOptions options, TimeProvider time, SpendMeter? spend = null)
{
    /// <summary>Sends, then parses and validates the answer; retries until valid or out of attempts.</summary>
    public async Task<T> SendAsync<T>(ChatRequest body, Func<ChatResponse?, (T? Value, string Problem)> interpret, CancellationToken cancellationToken)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new ThemeWriterException("DeepSeek:ApiKey is not configured. Set it with dotnet user-secrets (see README).");
        }

        var reason = "";
        var serviceFailed = false;
        for (var attempt = 1; attempt <= options.MaxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                await Task.Delay(options.RetryBaseDelay * Math.Pow(2, attempt - 2), time, cancellationToken).ConfigureAwait(false);
            }

            HttpResponseMessage response;
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
                {
                    Content = JsonContent.Create(body, DeepSeekJson.Default.ChatRequest),
                };
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
                response = await http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The deadline cut a request that was sent and is probably billed (D-048).
                ChargeUnknown(body);
                throw;
            }
            catch (HttpRequestException ex)
            {
                ChargeUnknown(body);
                (reason, serviceFailed) = ($"network error: {ex.Message}", true);
                continue;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                ChargeUnknown(body);
                (reason, serviceFailed) = ("timeout", true);
                continue;
            }

            using (response)
            {
                if (IsPermanent(response.StatusCode))
                {
                    throw new ThemeWriterException($"DeepSeek returned {(int)response.StatusCode} {Hint(response.StatusCode)}; not retried.");
                }

                if (!response.IsSuccessStatusCode)
                {
                    // A 429 is refused before any work; a 5xx may have run the model.
                    if (response.StatusCode != HttpStatusCode.TooManyRequests)
                    {
                        ChargeUnknown(body);
                    }

                    (reason, serviceFailed) = ($"HTTP {(int)response.StatusCode}", true);
                    continue;
                }

                ChatResponse? completion;
                try
                {
                    completion = await response.Content.ReadFromJsonAsync(DeepSeekJson.Default.ChatResponse, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    ChargeUnknown(body);
                    throw;
                }
                catch (JsonException)
                {
                    // A 200 with an HTML page or a cut-off body: retry like any other bad answer.
                    ChargeUnknown(body);
                    spend?.AddRejectedAnswer();
                    (reason, serviceFailed) = ("invalid response body", false);
                    continue;
                }

                Charge(completion, body);

                var (value, problem) = interpret(completion);
                if (value is not null)
                {
                    return value;
                }

                spend?.AddRejectedAnswer();
                (reason, serviceFailed) = (problem, false);
            }
        }

        throw new ThemeWriterException($"DeepSeek gave no usable answer after {options.MaxAttempts} attempts (last: {reason}).", transient: serviceFailed);
    }

    /// <summary>The usage object when present (also on answers rejected by validation), else the safe estimate.</summary>
    private void Charge(ChatResponse? completion, ChatRequest body)
    {
        if (spend is null)
        {
            return;
        }

        if (completion?.Usage is { } usage)
        {
            var hit = usage.PromptCacheHitTokens ?? 0;
            var miss = usage.PromptCacheMissTokens ?? Math.Max(0, usage.PromptTokens - hit);
            spend.AddChat(hit, miss, usage.CompletionTokens);
        }
        else
        {
            ChargeUnknown(body);
        }
    }

    private void ChargeUnknown(ChatRequest body) =>
        spend?.AddUnknownChat(body.Messages.Sum(m => SpendMeter.EstimateTokens(m.Content ?? "")), body.MaxTokens);

    internal static (string? Content, string Problem) Content(ChatResponse? completion)
    {
        var choice = completion?.Choices is [var first, ..] ? first : null;
        if (choice is null)
        {
            return (null, "no choices");
        }

        if (choice.FinishReason != "stop")
        {
            return (null, $"finish_reason {choice.FinishReason}");
        }

        var content = choice.Message?.Content;
        return string.IsNullOrWhiteSpace(content) ? (null, "blank content") : (content, "");
    }

    private static bool IsPermanent(HttpStatusCode status) =>
        status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired
            or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Forbidden;

    private static string Hint(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "(invalid API key)",
        HttpStatusCode.PaymentRequired => "(insufficient balance)",
        _ => "(request rejected)",
    };
}
