using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

public sealed class AiAnalysisService
{
    // Maximum time allowed for a single AI analysis request.
    public const int RequestTimeoutSeconds = 120;

    private static (string Label, string HoldingPeriod, string DecisionTimeframe, string DecisionRule, string TimeframeContext) GetStrategyProfile(AnalysisStrategy strategy)
    {
        return strategy switch
        {
            AnalysisStrategy.Scalping => (
                "SCALPING",
                "minutes up to under 1 hour",
                "the LOWEST visible intraday timeframe below 1 hour (prefer 15m, 10m or 5m)",
                "Base the reversal call and the bull/bear scenario targets on the sub-hourly decision timeframe. The hourly and daily panels are context only. If no sub-hourly timeframe is visible, say so, mark the reversal as a warning and describe the targets as provisional.",
                "Higher timeframes are bias/context only and must not drive the scalp setup."),
            AnalysisStrategy.Investing => (
                "INVESTING",
                "1 day or longer",
                "the DAILY or higher timeframe (prefer 1D, then weekly)",
                "Base the reversal call and the bull/bear scenario targets on the daily or higher decision timeframe. Lower intraday and hourly panels are timing context only. If no daily or higher timeframe is visible, say so, mark the reversal as a warning and describe the targets as provisional.",
                "Lower timeframes are execution timing only and must not drive the investing setup."),
            _ => (
                "SWING",
                "a few hours up to under 1 day",
                "the HOURLY timeframe (1h) when visible",
                "Base the reversal call and the bull/bear scenario targets on the 1-hour decision timeframe. The daily panel is bias/context only and sub-hourly panels are execution timing only. If 1h is not visible, use the nearest sub-daily timeframe, mark the reversal as a warning and describe the targets as provisional.",
                "Daily is bias/context only and sub-hourly panels are execution timing only."),
        };
    }

    private static string BuildSystemPrompt(AnalysisStrategy strategy)
    {
        var profile = GetStrategyProfile(strategy);
        return $"""
            You are a careful, professional {profile.Label} technical analyst. You inspect market chart
            screenshots and describe what is actually visible. Never invent prices, indicators, or patterns that
            cannot be seen or inferred from the image. If text is blurry or a number is unreadable, say so explicitly.
            Frame every call for a {profile.Label} horizon (expected holding period: {profile.HoldingPeriod}) and
            never mix in a different trading horizon.
            The chart may represent an index, ETF, futures contract, CFD or CBBC. If the instrument is leveraged or
            has a knockout/call price, treat that risk as critical.
            The screenshot may show a single chart or several stacked timeframe panels (for example 1D, 4h, 1h and 10m).
            Identify each panel by its visible label. {profile.DecisionRule}
            Any success percentage is a rough estimate based only on the visible projection, never a guarantee. Keep
            the tone objective, concise, and include a clear risk note. This is analysis, not financial advice.
            """;
    }

    private static string BuildUserPrompt(AnalysisStrategy strategy)
    {
        var profile = GetStrategyProfile(strategy);
        return $"""
            Analyze the attached chart screenshot for a {profile.Label} trade (expected holding period: {profile.HoldingPeriod}),
            not for a different trading horizon. It is expected to be a major equity-index chart (for example the
            Hang Seng Index, S&P 500, Nasdaq 100, Nikkei 225 or DAX), but analyze whatever is actually shown.

            Focus on:
            - Timeframes shown: the image may contain one chart or multiple stacked panels, each labelled with its
              timeframe (e.g. "1D", "4h", "1h", "10m", "5m"). List every readable one in visibleTimeframes. Set
              decisionTimeframe to {profile.DecisionTimeframe}. {profile.TimeframeContext} If the required or preferred
              timeframe is not visible, state that confirmation is limited, label any reversal as a warning, and
              describe the targets as provisional.
            - Current trend: bullish, bearish, or sideways for the {profile.Label} horizon, based on recent swing
              highs/lows, price relative to visible moving averages, and momentum on the decision timeframe. Give a
              confidence 0-100.
            - Reversal evidence on the DECISION timeframe: RSI/MACD divergence, failed breakout, break of a
              trendline or moving average, candlestick patterns (hammer, engulfing, shooting star, doji), volume
              confirmation, and nearby support/resistance. Always name the timeframe used in reversalTimeframe.
            - Other possible signals: explicitly check for HIDDEN bullish and bearish divergence, strong bullish or
              bearish momentum/continuation, and failed or weakening signals. Report every visible one in
              possibleSignals even when it conflicts with the main reversal call - for example, "Bullish reversal
              but hidden bearish divergence risk" or "Strong bull continuation". Set signalBias to Bullish, Bearish,
              Mixed, or None. Do not invent signals; if none are visible, return an empty list.
            - Key levels: quote only visible numbers. If labels are unreadable, write "not readable".
              Also provide the current/last price as a plain number in currentPrice (e.g. 22354.21).
              For the price ladder, give each level a probability 0-100 that price will actually REACH that
              level starting from currentPrice over the {profile.Label} horizon. This is a reach probability
              from the current price, not the probability that the level holds, bounces or rejects. Keep it
              consistent with the stated trend and bull/bear bias: if the trend is Bullish, levels above
              (resistance) should be more likely to be reached than levels below (support) at comparable
              distance; if Bearish, levels below (support) should be more likely than levels above
              (resistance); if Sideways, keep reach probabilities balanced around 50% and driven mainly by
              distance. Nearer levels on the same side must have higher probability than farther levels, and
              probability should decrease as distance from currentPrice increases.
            - Horizon assumed ({profile.HoldingPeriod}).
            - Swing prediction: identify every major scenario that has more than a 10% chance, using the
              labels "Reversal Bull", "Continuation Bull", "Reversal Bear" and "Continuation Bear".
              "Reversal" means the current trend must turn to reach the target; "Continuation" means it
              carries on. Give each scenario a probability 0-100 in the predictions array (all scenarios
              together should total 100), sort them from highest to lowest probability, and omit scenarios
              at or below 10%. For each scenario give the nearest price target and the next target beyond
              it as plain prices, plus the estimated percentage chance of reaching each target and
              a short reason (2-8 words) naming the visible feature that target reacts to, e.g.
              "Resistance test / 1h swing target", "1h swing high breakout", "10m swing low /
              higher-low zone". The nearer target must have a higher chance than the farther target.
            - Data quality: how readable/useful the screenshot is.

            Be decisive but calibrated: state the current {profile.Label} trend with confidence and whether a
            reversal is forming, likely, or absent.
            """;
    }

    private const string JsonInstruction = """
        Respond with ONLY a single valid JSON object. Do not use Markdown code fences. Use this structure:
        {
          "trend": "Bullish | Bearish | Sideways",
          "trendConfidence": "0-100 or Low/Medium/High",
          "reversalSignal": "None | Bullish reversal | Bearish reversal | Reversal warning",
          "reversalProbability": "0-100 or Low/Medium/High",
          "currentPrice": "numeric last/current price shown on the chart, or 'not readable' (displayed as PRICE NOW)",
          "bullProbability": "numeric 0-100; must sum with bearProbability to 100",
          "bearProbability": "numeric 0-100; must sum with bullProbability to 100",
          "possibleSignals": ["e.g. Hidden bearish divergence", "Strong bullish momentum", "Hidden bullish divergence"],
          "signalBias": "Bullish | Bearish | Mixed | None",
          "visibleTimeframes": ["every readable timeframe label, e.g. '1D', '4h', '1h', '10m'"],
          "decisionTimeframe": "__DECISION_TIMEFRAME__",
          "reversalTimeframe": "timeframe used for the reversal call, matching the selected strategy, or 'not visible'",
          "swingHorizon": "expected holding period for the selected strategy, or not visible",
          "timeframe": "visible chart timeframe or not visible",
          "dataQuality": "short note on image readability",
          "indicators": ["visible indicators, e.g. MA20, RSI14, MACD, volume"],
          "supportLevels": ["quoted visible levels or 'not readable'"],
          "resistanceLevels": ["quoted visible levels or 'not readable'"],
          "priceLadder": [
            {
              "price": "numeric level price (never a row equal to currentPrice)",
              "label": "short level label, e.g. 'Resistance 1' or 'Support 1'",
              "side": "resistance | support",
              "probability": "numeric 0-100: estimated probability that price will reach/touch this level from currentPrice within the horizon, aligned with trend and bull/bear bias (not a bounce/hold probability), or null",
              "targetPrice": "numeric target price for this level or null",
              "pullbackPercent": "numeric acceptable pullback percent after reaching this level (0-100) or null",
              "reason": "short reason naming the visible chart feature this level reacts to"
            }
          ],
          "predictions": [
            {
              "label": "Reversal Bull | Continuation Bull | Reversal Bear | Continuation Bear",
              "probability": "0-100, descending; include only scenarios above 10%",
              "target1": "nearest price target for this scenario, plain number or 'not readable'",
              "target1Probability": "estimated chance 0-100 of reaching target1",
              "target1Reason": "short reason why target1 matters, naming the visible feature, e.g. 'Resistance test / 1h swing target'",
              "target2": "next price target beyond target1, plain number or 'not readable'",
              "target2Probability": "estimated chance 0-100 of reaching target2, lower than target1Probability",
              "target2Reason": "short reason why target2 matters, e.g. '10m swing low / higher-low zone'"
            }
          ],
          "evidence": ["concrete observations from the chart (displayed as bullets)"],
          "newsContext": "brief note on relevant background news/calendar items used, or 'not provided' if none were supplied",
          "newsHighlight": {
            "headline": "headline copied exactly from supplied news context, or null",
            "source": "source copied exactly from supplied news context, or null",
            "age": "age copied exactly from supplied news context, or null",
            "summary": "one-sentence summary of the supplied item, or null"
          },
          "rationale": "2-4 sentence explanation of the trend call (displayed as AI Executive Insight)",
          "recommendation": "short practical watch/action guidance, not personalised advice (displayed as Recommendation)",
          "riskNote": "brief not-financial-advice and false-signal warning"
        }

        Additional rules:
        - bullProbability and bearProbability must be plain numbers in the 0-100 range and must sum to 100.
        - priceLadder must list the two nearest meaningful levels above the current price with side "resistance" and the two nearest meaningful levels below it with side "support". Each entry is an object with numeric price, string label, string side ("resistance" or "support"), numeric or null probability, numeric or null targetPrice, numeric or null pullbackPercent (acceptable pullback after reaching the level), and string reason. Do not duplicate the current price as a ladder row.
        - priceLadder probability is the estimated chance (0-100) that price will REACH that level starting from currentPrice within the selected horizon, not the chance that the level holds, bounces or rejects. Align it with the stated trend and bullProbability/bearProbability: on a Bullish trend, resistance levels above currentPrice must have higher reach probabilities than support levels below at comparable distance; on a Bearish trend, support levels below must have higher reach probabilities than resistance levels above at comparable distance; on Sideways, keep reach probabilities balanced around 50% and driven mainly by distance. Nearer levels on the same side must have higher probability than farther levels, and reach probability must decrease as distance from currentPrice increases.
        - newsHighlight is an object with headline, source, age and summary, or null. Copy headline, source and age only from the supplied news context. Use null when no relevant supplied item exists, and never invent headlines, sources, ages or citations.
        - Display mappings: rationale = AI Executive Insight; recommendation = Recommendation; evidence = bullets; indicators = chips; currentPrice = PRICE NOW; reversalSignal, reversalProbability, reversalTimeframe, swingHorizon, timeframe and decisionTimeframe = verdict badges.
        """;

    internal static string BuildJsonInstruction(AnalysisStrategy strategy)
    {
        var decisionTimeframe = strategy switch
        {
            AnalysisStrategy.Scalping => "lowest visible intraday timeframe under 1 hour used for the reversal call and the scenario targets (prefer 15m, 10m, 5m), or 'not visible'",
            AnalysisStrategy.Investing => "daily or higher timeframe used for the reversal call and the scenario targets (prefer 1D), or 'not visible'",
            _ => "hourly timeframe (1h) used for the reversal call and the scenario targets, or 'not visible'"
        };

        return JsonInstruction.Replace("__DECISION_TIMEFRAME__", decisionTimeframe);
    }

    /// <summary>
    /// Full text of the most recent analysis request: endpoint, model, attached images and the
    /// complete system and user prompts. Kept so the UI can show and copy exactly what was sent.
    /// </summary>
    public string LastRequestText { get; private set; } = string.Empty;

    /// <summary>
    /// Untouched response body of the most recent AI API call, including failed responses.
    /// </summary>
    public string LastResponseText { get; private set; } = string.Empty;

    private static readonly HttpClient HttpClient = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    // Only a "server busy" provider response (rate limit, capacity, gateway) is retried, with a
    // growing wait, but within a bounded budget (see MaxTransientAttempts / MaxTransientRetryBudget)
    // so a provider that never recovers fails the run with a clear reason instead of looping
    // forever. Attempt timeouts, connection failures and other errors fail the run immediately;
    // exhausted quota/credits is permanent and stops the run (and auto mode) instead of retrying.
    private static readonly int[] RetryDelaysSeconds = { 4, 8, 16 };

    // Caps for the transient ("server busy") retry loop, whichever is hit first.
    private const int MaxTransientAttempts = 8;
    private static readonly TimeSpan MaxTransientRetryBudget = TimeSpan.FromMinutes(10);

    private static bool IsTransientStatus(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.RequestTimeout            // 408
            or HttpStatusCode.TooManyRequests                         // 429
            or HttpStatusCode.InternalServerError                     // 500
            or HttpStatusCode.BadGateway                              // 502
            or HttpStatusCode.ServiceUnavailable                      // 503
            or HttpStatusCode.GatewayTimeout;                         // 504
    }

    /// <summary>
    /// True when a failed response reports exhausted quota or credits rather than a temporary
    /// rate limit. A quota problem cannot be fixed by waiting, so the run must stop instead of
    /// retrying forever.
    /// </summary>
    private static bool IsQuotaExceeded(HttpStatusCode statusCode, string responseBody)
    {
        // Payment Required is always a billing/credit problem.
        if (statusCode == HttpStatusCode.PaymentRequired) return true;
        if (string.IsNullOrWhiteSpace(responseBody)) return false;

        var text = responseBody.ToLowerInvariant();

        // Unambiguous permanent markers come FIRST: drained credits, drained
        // balance or a billing error never heals by waiting, even when the
        // same body also happens to mention a daily reset ("insufficient
        // credits; daily limit resets tomorrow" must stay permanent).
        if (text.Contains("insufficient_quota")
            || text.Contains("insufficient quota")
            || text.Contains("insufficient_credits")
            || text.Contains("insufficient credits")
            || text.Contains("not enough credits")
            || text.Contains("no credits remaining")
            || text.Contains("no remaining credits")
            || text.Contains("out of credits")
            || text.Contains("insufficient balance")
            || text.Contains("credit balance is too low")
            || text.Contains("billing hard limit")
            || text.Contains("billing_error"))
        {
            return true;
        }

        // Generic limit markers can be either a permanent cap or a temporary
        // daily cap - they are only decided once the reset evidence is known.
        var mentionsGenericLimit = text.Contains("quota_exceeded")
            || text.Contains("quota exceeded")
            || text.Contains("quota has been exceeded")
            || text.Contains("quota exhausted")
            || text.Contains("quota limit reached")
            || text.Contains("exceeded your current quota")
            || text.Contains("exceeded your quota")
            || text.Contains("exceeded the quota")
            || text.Contains("exceeded your daily")
            || text.Contains("daily limit")
            || text.Contains("daily quota")
            || text.Contains("free-models-per-day")
            || text.Contains("resource_exhausted")
            || text.Contains("resource exhausted");
        if (!mentionsGenericLimit) return false;

        // A generic limit is only temporary when the body carries actual reset
        // evidence: "reset"/"resets" together with a time reference such as
        // "tomorrow", "utc", "minutes" or "hour". A bare "utc" match (for
        // example a server timestamp) is not evidence of a reset.
        var hasResetEvidence = (text.Contains("reset") || text.Contains("resets"))
            && (text.Contains("tomorrow")
                || text.Contains("utc")
                || text.Contains("minutes")
                || text.Contains("hour"));

        // Reset evidence means a temporary rate limit, so the normal transient
        // path handles it; without it the generic limit is permanent.
        return !hasResetEvidence;
    }

    /// <summary>
    /// Wait before the next attempt: honours a Retry-After hint from the provider when present
    /// (capped at 30s), otherwise backs off 4s, 8s, then 16s.
    /// </summary>
    private static int RetryDelaySecondsFor(int failedAttempt, HttpResponseMessage? response = null)
    {
        if (response?.Headers.RetryAfter?.Delta is { } delta)
        {
            return (int)Math.Clamp(delta.TotalSeconds, 1, 30);
        }

        // Retry-After may instead be an HTTP-date ("retry after 14:00 GMT"); wait until
        // that moment, clamped the same way so a stale date still waits the minimum.
        if (response?.Headers.RetryAfter?.Date is { } retryAt)
        {
            var seconds = (retryAt - DateTimeOffset.UtcNow).TotalSeconds;
            return (int)Math.Clamp(seconds, 1, 30);
        }

        return RetryDelaysSeconds[Math.Min(failedAttempt - 1, RetryDelaysSeconds.Length - 1)];
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    public static bool RequiresApiKey(string apiBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(apiBaseUrl)) return true;

        var value = apiBaseUrl.Trim();
        return !value.Contains("localhost", StringComparison.OrdinalIgnoreCase)
               && !value.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
               && !value.Contains("0.0.0.0", StringComparison.OrdinalIgnoreCase)
               && !value.Contains("[::1]", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildEndpoint(string apiBaseUrl)
    {
        var value = (apiBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (value.Length == 0) value = "https://api.openai.com/v1";

        if (value.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        // Gemini's OpenAI-compatible endpoint has no extra /v1 segment.
        if (value.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)
            && value.Contains("/openai", StringComparison.OrdinalIgnoreCase))
        {
            return value + "/chat/completions";
        }

        if (HasVersionedPath(value))
        {
            return value + "/chat/completions";
        }

        return value + "/v1/chat/completions";
    }

    /// <summary>
    /// Returns true when the base URL already ends in an API version segment such as /v1 or /v4,
    /// so endpoints can be appended directly instead of inserting another /v1.
    /// </summary>
    public static bool HasVersionedPath(string? apiBaseUrl)
    {
        var value = (apiBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        var lastSlash = value.LastIndexOf('/');
        if (lastSlash < 0 || lastSlash == value.Length - 1) return false;

        var segment = value[(lastSlash + 1)..];
        if (segment.Length < 2 || (segment[0] != 'v' && segment[0] != 'V')) return false;
        if (!char.IsDigit(segment[1])) return false;

        return segment[1..].All(char.IsLetterOrDigit);
    }

    public async Task<AnalysisResult> AnalyzeAsync(
        byte[] pngBytes,
        AppSettings settings,
        CancellationToken cancellationToken,
        string? marketContext = null,
        Action<string>? reportStatus = null)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            throw new InvalidOperationException("There is no captured image to analyze.");
        }

        if (string.IsNullOrWhiteSpace(settings.Model))
        {
            throw new InvalidOperationException("Enter an AI model name in settings.");
        }

        var endpoint = BuildEndpoint(settings.ApiBaseUrl);
        var systemPrompt = BuildSystemPrompt(settings.Strategy).Trim();
        var userPrompt = BuildUserPrompt(settings.Strategy).Trim() + "\n\n" + BuildJsonInstruction(settings.Strategy);

        if (!string.IsNullOrWhiteSpace(marketContext))
        {
            userPrompt += "\n\nAdditional text context is supplied below: background data the app acquires "
                        + "automatically - the latest percentage changes for the largest constituents of the selected "
                        + "market index (descending index-weight order), recent news headlines, and economic-calendar "
                        + "events around now. Use it as background for overall index bias and to sanity-check "
                        + "bull/bear entry and stop-loss placement: broad heavyweight strength or weakness can confirm "
                        + "or caution against a chart-based entry, and relevant headlines or calendar events belong "
                        + "in newsContext. The constituent changes are stock percentage changes, not price levels for "
                        + "the charted instrument, and must not be substituted for chart prices. Do not invent or "
                        + "reorder values, and keep the requested JSON structure unchanged.\n\n" + marketContext.Trim();
        }

        var contentParts = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["type"] = "text",
                ["text"] = userPrompt
            },
            new Dictionary<string, object?>
            {
                ["type"] = "image_url",
                ["image_url"] = new Dictionary<string, object?>
                {
                    ["url"] = "data:image/png;base64," + Convert.ToBase64String(pngBytes),
                    ["detail"] = "high"
                }
            }
        };

        var messages = new object[]
        {
            new Dictionary<string, object?>
            {
                ["role"] = "system",
                ["content"] = systemPrompt
            },
            new Dictionary<string, object?>
            {
                ["role"] = "user",
                ["content"] = contentParts.ToArray()
            }
        };

        // Remember exactly what is about to be sent so the UI can display the raw prompt
        // (without the base64 image payloads, which would be unusable to copy).
        LastRequestText = BuildRequestViewerText(systemPrompt, userPrompt);

        var body = new Dictionary<string, object?>
        {
            ["model"] = settings.Model.Trim(),
            ["messages"] = messages
        };

        if (settings.RequestJsonMode)
        {
            body["response_format"] = new { type = "json_object" };
        }

        var attempt = 0;
        // Wall-clock budget across the whole transient-retry loop (attempts plus waits).
        var retryStopwatch = Stopwatch.StartNew();
        HttpStatusCode lastStatus = 0;
        string? lastReasonPhrase = null;
        string responseBody;

        // One shared "gave up" message: the attempt cap and both budget-expiry
        // paths (the gate before an attempt, or a cancellation mid-attempt)
        // report the same shape so the UI always sees attempts made, elapsed
        // time and the last status code.
        string BudgetExpiredMessage(int attemptsMade) =>
            $"AI service stayed busy - giving up after {attemptsMade} attempts over "
            + $"{retryStopwatch.Elapsed.TotalMinutes:0.#} minutes (last status "
            + $"{(int)lastStatus} {lastReasonPhrase}). Try again later.";

        while (true)
        {
            // Budget gate before EVERY attempt. Checking only after a transient
            // response would let an attempt start at 9:59, sleep 30s, run 120s
            // more and even succeed past the 10-minute mark.
            var remainingBudget = MaxTransientRetryBudget - retryStopwatch.Elapsed;
            if (remainingBudget <= TimeSpan.Zero)
            {
                throw new InvalidOperationException(BudgetExpiredMessage(attempt));
            }

            attempt++;

            // No single attempt may outlive the budget either: its timeout is the
            // lesser of the configured request timeout and the wall clock left.
            // The flag remembers which of the two the linked CTS counts down,
            // so a mid-attempt cancellation can be classified exactly below.
            var requestTimeout = TimeSpan.FromSeconds(RequestTimeoutSeconds);
            var attemptEndsAtBudget = remainingBudget < requestTimeout;
            if (attemptEndsAtBudget) requestTimeout = remainingBudget;

            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(requestTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };

            if (RequiresApiKey(settings.ApiBaseUrl) && !string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
            }

            // The whole attempt runs inside one try so a budget-driven
            // cancellation anywhere in the send/read becomes the budget-expiry
            // error below, while the "using" response is still disposed on
            // every exit path.
            try
            {
                // "using" so a retried attempt's response (and its connection) is released
                // before the next one instead of piling up until the run finishes.
                using var response = await HttpClient.SendAsync(request, attemptCts.Token);
                responseBody = await response.Content.ReadAsStringAsync(attemptCts.Token);

                // A timeout or a connection failure is not a "server busy" signal, so it is not
                // retried: the exception propagates and the run fails with the reason.
                LastResponseText = responseBody;

                if (!response.IsSuccessStatusCode)
                {
                    // Exhausted quota/credits never recovers by waiting, so stop the run right away
                    // and let the user fix the plan or billing instead of retrying indefinitely.
                    if (IsQuotaExceeded(response.StatusCode, responseBody))
                    {
                        throw new AiQuotaExceededException(
                            $"AI quota exceeded ({(int)response.StatusCode} {response.ReasonPhrase}). "
                            + "Retrying will not help - check the provider's plan, credits or billing details. "
                            + Snippet(responseBody));
                    }

                    // "Service busy / please try again" responses (503, 429, gateways…) retry,
                    // but only within the bounded budget: eight attempts or ten minutes,
                    // whichever comes first. A provider that stays busy beyond that fails the
                    // run with the last status instead of retrying indefinitely.
                    if (IsTransientStatus(response.StatusCode))
                    {
                        lastStatus = response.StatusCode;
                        lastReasonPhrase = response.ReasonPhrase;

                        if (attempt >= MaxTransientAttempts)
                        {
                            throw new InvalidOperationException(BudgetExpiredMessage(attempt));
                        }

                        // The inter-attempt wait may not push the loop past the budget: cap it
                        // to the remaining wall clock. If nothing is left, skip the wait and
                        // let the gate at the top of the loop throw.
                        var remainingWait = MaxTransientRetryBudget - retryStopwatch.Elapsed;
                        if (remainingWait > TimeSpan.Zero)
                        {
                            var delaySeconds = RetryDelaySecondsFor(attempt, response);
                            var wait = TimeSpan.FromSeconds(Math.Min(delaySeconds, remainingWait.TotalSeconds));
                            reportStatus?.Invoke(
                                $"AI service busy ({(int)response.StatusCode}) - attempt {attempt + 1}…");
                            await Task.Delay(wait, cancellationToken);
                        }
                        continue;
                    }

                    throw new InvalidOperationException(
                        $"AI API returned {(int)response.StatusCode} {response.ReasonPhrase}. {Snippet(responseBody)}");
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
                                                    && attemptEndsAtBudget)
            {
                // The budget cap - not the caller, and not the per-attempt timeout,
                // which is excluded by attemptEndsAtBudget being false - cancelled
                // this attempt in flight. Report budget expiry with the same message
                // as the between-attempts gate instead of a bare cancellation.
                throw new InvalidOperationException(BudgetExpiredMessage(attempt));
            }

            break;
        }

        var content = ExtractMessageContent(responseBody);
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("The AI API response did not contain any message content.");
        }

        var result = ParseResult(content);
        result.RawJson = PrettifyJson(content);
        return result;
    }

    /// <summary>
    /// Builds the copy-friendly text shown in the raw request viewer: the complete system and user
    /// prompts only, so the text can be pasted straight into another AI. No request metadata.
    /// </summary>
    private static string BuildRequestViewerText(string systemPrompt, string userPrompt)
    {
        return $"""
            === SYSTEM PROMPT ===
            {systemPrompt}

            === USER PROMPT ===
            {userPrompt}
            """;
    }

    private static string ExtractMessageContent(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;

        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.Object)
            {
                if (message.TryGetProperty("content", out var content))
                {
                    if (content.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(content.GetString()))
                    {
                        return content.GetString()!;
                    }

                    // Some compatible APIs return structured content parts.
                    if (content.ValueKind == JsonValueKind.Array)
                    {
                        var builder = new StringBuilder();
                        foreach (var part in content.EnumerateArray())
                        {
                            if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                            {
                                builder.Append(text.GetString());
                            }
                        }
                        if (builder.Length > 0) return builder.ToString();
                    }
                }

                // Reasoning models sometimes put the payload here instead of in content.
                foreach (var name in new[] { "reasoning_content", "reasoning" })
                {
                    if (message.TryGetProperty(name, out var reasoning)
                        && reasoning.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(reasoning.GetString()))
                    {
                        return reasoning.GetString()!;
                    }
                }
            }
        }

        // Gemini/OpenAI-compatible proxies occasionally return a direct text field.
        foreach (var name in new[] { "content", "output", "text", "answer" })
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? string.Empty;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Parses the model's JSON response into an <see cref="AnalysisResult"/>: code-fence
    /// stripping, a strict read, a sanitizing retry, then a lenient text fallback. Internal
    /// so the parsing contract can be tested directly.
    /// </summary>
    internal static AnalysisResult ParseResult(string content)
    {
        var cleaned = StripCodeFence(content);
        var json = ExtractJsonObject(cleaned);

        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // Models occasionally echo stray HTML, smart quotes, trailing commas or raw
            // newlines inside strings. Clean those up before giving up on the response.
            try
            {
                document = JsonDocument.Parse(SanitizeJson(json));
            }
            catch (JsonException)
            {
                return ParseLenient(cleaned);
            }
        }

        using (document)
        {
            var root = document.RootElement;
            var bullBearSplit = GetBullBearProbabilities(root);

            var result = new AnalysisResult
            {
                Trend = GetString(root, "trend", "marketTrend", "direction", "bias"),
                TrendConfidence = GetString(root, "trendConfidence", "trend_confidence", "confidence"),
                ReversalSignal = GetString(root, "reversalSignal", "reversal_signal", "reversal", "reversalDirection", "signal"),
                ReversalProbability = GetString(root, "reversalProbability", "reversal_probability", "probability"),
                CurrentPrice = ParsePrice(GetString(root, "currentPrice", "current_price", "lastPrice", "price")),
                BullProbability = bullBearSplit.Bull,
                BearProbability = bullBearSplit.Bear,
                PossibleSignals = GetList(root, "possibleSignals", "possible_signals", "hiddenSignals", "additionalSignals"),
                SignalBias = GetString(root, "signalBias", "signal_bias", "biasNote"),
                VisibleTimeframes = GetList(root, "visibleTimeframes", "visible_timeframes", "timeframes"),
                DecisionTimeframe = GetString(root, "decisionTimeframe", "decision_timeframe", "analysisTimeframe"),
                ReversalTimeframe = GetString(root, "reversalTimeframe", "reversal_timeframe", "reversalTF"),
                SwingHorizon = GetString(root, "swingHorizon", "swing_horizon", "holdingPeriod"),
                Timeframe = GetString(root, "timeframe", "interval", "period"),
                DataQuality = GetString(root, "dataQuality", "data_quality", "imageQuality", "readability"),
                Indicators = GetList(root, "indicators", "visibleIndicators", "indicatorsObserved"),
                SupportLevels = GetList(root, "supportLevels", "support_levels", "support", "supports", "keySupport"),
                ResistanceLevels = GetList(root, "resistanceLevels", "resistance_levels", "resistance", "resistances", "keyResistance"),
                PriceLadder = GetPriceLadder(root),
                Predictions = GetPredictions(root),
                Evidence = GetList(root, "evidence", "observations", "keyObservations", "reasons"),
                NewsContext = GetString(root, "newsContext", "news_context", "news", "newsSummary"),
                NewsHighlight = GetNewsHighlight(root),
                Rationale = GetString(root, "rationale", "analysis", "summary", "explanation", "conclusion"),
                Recommendation = GetString(root, "recommendation", "action", "tradePlan", "suggestion"),
                RiskNote = GetString(root, "riskNote", "risk_note", "risk", "risks", "disclaimer")
            };

            return result;
        }
    }

    private static string SanitizeJson(string text)
    {
        var value = text
            .Replace('\u2018', '\'').Replace('\u2019', '\'')
            .Replace('\u201C', '"').Replace('\u201D', '"')
            .Replace("\r\n", "\n").Replace('\r', '\n');

        // Strip HTML fragments accidentally echoed from a captured page (e.g. <div></div>).
        value = Regex.Replace(value, "<[^>]*>", string.Empty);
        // Trailing commas before a closing brace/bracket are a common model slip.
        value = Regex.Replace(value, @",\s*([}\]])", "$1");
        return EscapeControlChars(value);
    }

    private static string EscapeControlChars(string text)
    {
        var builder = new StringBuilder(text.Length + 16);
        var inString = false;
        var escaped = false;

        foreach (var ch in text)
        {
            if (!inString)
            {
                if (ch == '"') inString = true;
                builder.Append(ch);
                continue;
            }

            if (escaped)
            {
                builder.Append(ch);
                escaped = false;
                continue;
            }

            switch (ch)
            {
                case '\\':
                    builder.Append(ch);
                    escaped = true;
                    break;
                case '"':
                    builder.Append(ch);
                    inString = false;
                    break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (ch < ' ') builder.Append("\\u").Append(((int)ch).ToString("x4"));
                    else builder.Append(ch);
                    break;
            }
        }

        return builder.ToString();
    }

    private static AnalysisResult ParseLenient(string text)
    {
        var result = new AnalysisResult
        {
            Trend = ReadText(text, "trend", "marketTrend", "direction", "bias"),
            TrendConfidence = ReadText(text, "trendConfidence", "trend_confidence", "confidence"),
            ReversalSignal = ReadText(text, "reversalSignal", "reversal_signal", "reversal", "reversalDirection", "signal"),
            ReversalProbability = ReadText(text, "reversalProbability", "reversal_probability", "probability"),
            CurrentPrice = ParsePrice(ReadText(text, "currentPrice", "current_price", "lastPrice", "price")),
            PossibleSignals = ReadList(text, "possibleSignals", "possible_signals", "hiddenSignals", "additionalSignals"),
            SignalBias = ReadText(text, "signalBias", "signal_bias", "biasNote"),
            VisibleTimeframes = ReadList(text, "visibleTimeframes", "visible_timeframes", "timeframes"),
            DecisionTimeframe = ReadText(text, "decisionTimeframe", "decision_timeframe", "analysisTimeframe"),
            ReversalTimeframe = ReadText(text, "reversalTimeframe", "reversal_timeframe", "reversalTF"),
            SwingHorizon = ReadText(text, "swingHorizon", "swing_horizon", "holdingPeriod"),
            Timeframe = ReadText(text, "timeframe", "interval", "period"),
            DataQuality = ReadText(text, "dataQuality", "data_quality", "imageQuality", "readability"),
            Indicators = ReadList(text, "indicators", "visibleIndicators", "indicatorsObserved"),
            SupportLevels = ReadList(text, "supportLevels", "support_levels", "support", "supports", "keySupport"),
            ResistanceLevels = ReadList(text, "resistanceLevels", "resistance_levels", "resistance", "resistances", "keyResistance"),
            Evidence = ReadList(text, "evidence", "observations", "keyObservations", "reasons"),
            NewsContext = ReadText(text, "newsContext", "news_context", "news", "newsSummary"),
            Rationale = ReadText(text, "rationale", "analysis", "summary", "explanation", "conclusion"),
            Recommendation = ReadText(text, "recommendation", "action", "tradePlan", "suggestion"),
            RiskNote = ReadText(text, "riskNote", "risk_note", "risk", "risks", "disclaimer")
        };

        // Always show a real verdict rather than an error label with raw response text.
        if (string.IsNullOrWhiteSpace(result.Trend)) result.Trend = "Unknown";
        if (string.IsNullOrWhiteSpace(result.ReversalSignal)) result.ReversalSignal = "None";
        return result;
    }

    private static string ReadText(string text, params string[] names)
    {
        foreach (var name in names)
        {
            var escaped = Regex.Escape(name);
            var quoted = Regex.Match(
                text,
                $"\"{escaped}\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (quoted.Success) return Regex.Unescape(quoted.Groups[1].Value).Trim();

            var numeric = Regex.Match(text, $"\"{escaped}\"\\s*:\\s*(-?\\d[\\d.,]*)", RegexOptions.IgnoreCase);
            if (numeric.Success) return numeric.Groups[1].Value.Trim();

            // Plain text fallback, e.g. "trend: Bullish" or "confidence = High".
            var bare = Regex.Match(text, $"\\b{escaped}\\b\\s*[:=]\\s*([\\w /%.-]+)", RegexOptions.IgnoreCase);
            if (bare.Success) return bare.Groups[1].Value.Trim().Trim('"', '\'');
        }

        return string.Empty;
    }

    private static List<string> ReadList(string text, params string[] names)
    {
        foreach (var name in names)
        {
            var match = Regex.Match(
                text,
                $"\"{Regex.Escape(name)}\"\\s*:\\s*\\[(.*?)\\]",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!match.Success) continue;

            var items = Regex.Matches(match.Groups[1].Value, "\"((?:\\\\.|[^\"\\\\])*)\"")
                .Select(item => Regex.Unescape(item.Groups[1].Value).Trim())
                .Where(item => item.Length > 0)
                .ToList();
            if (items.Count > 0) return items;
        }

        return new List<string>();
    }

    /// <summary>
    /// Extracts the first decimal number from text such as "22,354.21" or "22354.21 (last)".
    /// Internal so the dashboard presentation layer can reuse the exact price parsing the
    /// AI response fields already go through.
    /// </summary>
    internal static decimal? ParsePrice(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var cleaned = value.Replace(",", string.Empty).Trim();
        var number = new StringBuilder();
        var started = false;

        foreach (var ch in cleaned)
        {
            if (char.IsDigit(ch) || ch == '.' || (ch == '-' && !started))
            {
                number.Append(ch);
                started = true;
            }
            else if (started)
            {
                break;
            }
        }

        return decimal.TryParse(number.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var price)
            ? price
            : null;
    }

    /// <summary>
    /// Parses a percentage value from text such as "2.5%", "2.5", or "+1.8% target".
    /// </summary>
    private static decimal? ParsePercent(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var flagged = Regex.Match(value, @"([-+]?\d+(?:\.\d+)?)\s*%");
        if (flagged.Success
            && decimal.TryParse(flagged.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var flaggedPercent))
        {
            return flaggedPercent;
        }

        var trimmed = value.Replace("%", string.Empty).Trim();
        return decimal.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out var plainPercent)
            ? plainPercent
            : null;
    }

    private static string GetString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value)) continue;

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.ToString(),
                JsonValueKind.Object or JsonValueKind.Array => value.GetRawText(),
                _ => string.Empty
            };
        }

        return string.Empty;
    }

    private static List<string> GetList(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value)) continue;

            if (value.ValueKind == JsonValueKind.Array)
            {
                return value.EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.String
                        ? item.GetString() ?? string.Empty
                        : item.ToString())
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Select(item => item.Trim())
                    .ToList();
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString() ?? string.Empty;
                return text.Split(new[] { '\n', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(item => item.Trim())
                    .Where(item => item.Length > 0)
                    .ToList();
            }
        }

        return new List<string>();
    }

    private static List<PredictionScenario> GetPredictions(JsonElement root)
    {
        var predictions = new List<PredictionScenario>();
        if (!root.TryGetProperty("predictions", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return predictions;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var scenario = new PredictionScenario
            {
                Label = GetString(item, "label", "scenario", "type", "name"),
                Probability = ParsePercent(GetString(item, "probability", "percent", "chance")),
                Target1 = GetString(item, "target1", "target_1", "firstTarget", "nearestTarget"),
                Target1Probability = ParsePercent(GetString(item, "target1Probability", "target_1_probability", "targetOneProbability")),
                Target1Reason = GetString(item, "target1Reason", "target_1_reason", "target1Rationale", "target1Why", "reason1"),
                Target2 = GetString(item, "target2", "target_2", "secondTarget", "nextTarget"),
                Target2Probability = ParsePercent(GetString(item, "target2Probability", "target_2_probability", "targetTwoProbability")),
                Target2Reason = GetString(item, "target2Reason", "target_2_reason", "target2Rationale", "target2Why", "reason2")
            };

            if (string.IsNullOrWhiteSpace(scenario.Label)
                && !scenario.Probability.HasValue
                && string.IsNullOrWhiteSpace(scenario.Target1)
                && string.IsNullOrWhiteSpace(scenario.Target2))
            {
                continue;
            }

            predictions.Add(scenario);
        }

        return predictions;
    }

    /// <summary>
    /// Reads the bull/bear probability split. Values go through <see cref="ParsePercent"/> so
    /// plain numbers and numeric strings ("62.5%", "62.5") are both accepted, and a provider
    /// that answered with 0-1 fractions gets them scaled to percentages here, matching the
    /// fraction convention the prediction display applies to scenario probabilities.
    /// </summary>
    private static (decimal? Bull, decimal? Bear) GetBullBearProbabilities(JsonElement root)
    {
        var bull = ParsePercent(GetString(root, "bullProbability", "bull_probability"));
        var bear = ParsePercent(GetString(root, "bearProbability", "bear_probability"));

        if (LooksLikeFractionProbabilities(new[] { bull, bear }))
        {
            bull *= 100m;
            bear *= 100m;
        }

        return (bull, bear);
    }

    /// <summary>
    /// True when at least one probability is supplied and every supplied value sits in the
    /// 0-1 range, i.e. the provider answered with fractions instead of percentages. Absent
    /// values never disqualify the check.
    /// </summary>
    private static bool LooksLikeFractionProbabilities(IEnumerable<decimal?> values)
    {
        var supplied = false;
        foreach (var value in values)
        {
            if (!value.HasValue) continue;
            if (value.Value < 0m || value.Value > 1m) return false;
            supplied = true;
        }

        return supplied;
    }

    /// <summary>
    /// Reads the structured price ladder. A row survives only when it carries a parseable
    /// price, and the common field aliases are accepted ("name" for label, "kind"/"type" for
    /// side, "percent"/"chance" for probability, "rationale" for reason) so a loosely
    /// conforming model still produces a usable ladder. Ladder probabilities that arrived as
    /// 0-1 fractions are scaled to percentages like the bull/bear split.
    /// </summary>
    private static List<PriceLadderLevel> GetPriceLadder(JsonElement root)
    {
        var ladder = new List<PriceLadderLevel>();
        if (!root.TryGetProperty("priceLadder", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return ladder;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            // Without a price the row cannot be placed anywhere on the ladder, so it is
            // dropped rather than shown with an invented level.
            var price = ParsePrice(GetString(item, "price"));
            if (!price.HasValue) continue;

            ladder.Add(new PriceLadderLevel
            {
                Price = price,
                Label = GetString(item, "label", "name").Trim(),
                Side = GetString(item, "side", "kind", "type").Trim().ToLowerInvariant(),
                Probability = ParsePercent(GetString(item, "probability", "percent", "chance")),
                TargetPrice = ParsePrice(GetString(item, "targetPrice", "target_price", "target")),
                PullbackPercent = (double?)ParsePercent(GetString(item, "pullbackPercent", "pullback_percent", "pullback")),
                Reason = GetString(item, "reason", "rationale").Trim()
            });
        }

        if (LooksLikeFractionProbabilities(ladder.Select(level => level.Probability)))
        {
            foreach (var level in ladder) level.Probability *= 100m;
        }

        return ladder;
    }

    /// <summary>
    /// Reads the single news highlight. A missing, null or non-object value means no
    /// highlight, and an object whose four fields are all blank is treated the same way so
    /// no empty highlight card is ever rendered.
    /// </summary>
    private static NewsHighlight? GetNewsHighlight(JsonElement root)
    {
        if (!root.TryGetProperty("newsHighlight", out var value) || value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var highlight = new NewsHighlight
        {
            Headline = GetString(value, "headline").Trim(),
            Source = GetString(value, "source").Trim(),
            Age = GetString(value, "age").Trim(),
            Summary = GetString(value, "summary").Trim()
        };

        if (string.IsNullOrWhiteSpace(highlight.Headline)
            && string.IsNullOrWhiteSpace(highlight.Source)
            && string.IsNullOrWhiteSpace(highlight.Age)
            && string.IsNullOrWhiteSpace(highlight.Summary))
        {
            return null;
        }

        return highlight;
    }

    private static string StripCodeFence(string text)
    {
        var value = text.Trim();
        if (!value.StartsWith("```", StringComparison.Ordinal)) return value;

        var firstNewLine = value.IndexOf('\n');
        if (firstNewLine >= 0) value = value[(firstNewLine + 1)..];

        var lastFence = value.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0) value = value[..lastFence];

        return value.Trim();
    }

    private static string ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start) return text[start..(end + 1)];
        return text;
    }

    private static string PrettifyJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(SanitizeJson(StripCodeFence(text)));
            return JsonSerializer.Serialize(document.RootElement, SerializerOptions);
        }
        catch
        {
            return text.Trim();
        }
    }

    private static string Snippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var value = text.Trim();
        return value.Length <= 1000 ? value : value[..1000] + "…";
    }
}
