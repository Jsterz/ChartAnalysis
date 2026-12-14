# Chart Analysis AI

A small WPF app that captures a window (for example Firefox showing a trading chart for a major index), sends the screenshot to an OpenAI-compatible vision API, and displays a structured bull/bear/reversal analysis.

## Build and run

```powershell
dotnet build
dotnet run
```

Or open `ChartAnalysis.slnx` / `ChartAnalysis.csproj` in Visual Studio and press F5.

Requires Windows and .NET 10. No third-party NuGet packages are used.

## Single-file builds and cleanup

Both **Debug** and **Release** builds publish a self-contained single-file executable directly into their configuration folder:

```text
bin\Debug\ChartAnalysis.exe
bin\Release\ChartAnalysis.exe
```

- `bin\Release` is flattened after publishing — only `ChartAnalysis.exe` remains there.
- `bin\Debug` is also flattened (no subfolders) and keeps the normal debug DLLs so F5 and `dotnet run` still work.
- Each EXE contains the app plus the .NET runtime and WPF dependencies (`win-x64`, about 65 MB).

Build from Visual Studio or with:

```powershell
dotnet build -c Debug
dotnet build -c Release
```

A **Release** build produces a self-contained, single-file, compressed `bin\Release\ChartAnalysis.exe` (about 65–80 MB, no .NET runtime needed on the target PC) and does **not** launch it. Rebuilding closes any previously launched instance so the EXE can be replaced.

Clean removes the **entire `bin` folder** in either configuration:

```powershell
dotnet clean -c Debug
dotnet clean -c Release
```

**Clean Solution** in Visual Studio does the same. The next build recreates the configuration folder.

## Setup

1. Open the far-right ☰ menu and choose **Settings**. Under **Capture & Analyze**, choose the **Market index** (default **Hang Seng Index (HSI)**). The list is alphabetical and covers the major global indices: CAC 40, DAX, Dow Jones Industrial Average, FTSE 100, Hang Seng Index, KOSPI, Nasdaq 100, Nikkei 225, S&P 500, S&P/ASX 200, Sensex and Shanghai Composite. A browser window or tab whose title contains the selected index's keyword is chosen first; you can also pick the chart window manually with **Refresh**.
2. On first run, the app defaults to **Gemini (free tier)** with model `gemini-flash-lite-latest`. Open the far-right ☰ menu and choose **Settings** to change the **Provider** (listed alphabetically: Custom, Gemini, Nvidia, OpenRouter); switching providers resets the model to that provider's latest free model (`gemini-flash-lite-latest`, `nvidia/nemotron-3.5-super-vl-120b-a12b`, or `openrouter/free`):
   - **Custom** — selecting it clears the base URL, API key, and model fields; enter your own OpenAI-compatible base URL and key.
   - **Gemini (free tier)** — default; key and base URL are filled in automatically.
   - **Nvidia** — key and base URL (`https://integrate.api.nvidia.com/v1`) are filled in automatically.
   - **OpenRouter (free models)** — key and base URL are filled in automatically; only free models are listed.
3. The **Models** dropdown is limited to free vision models verified to work with the built-in keys (for example, Gemini 2.5 returns 404 for this key, so it is excluded). Click **Refresh** to re-query the provider's live list and keep only those verified entries. With **Custom** selected, Refresh queries `{API base URL}/models` using the URL and key currently entered below and shows every returned chat model, free or paid (excluding obvious audio/text-only entries); you can also type a model name directly. Versioned base URLs such as `https://api.z.ai/api/paas/v4/` are supported — models are read from `/models` and requests are sent to `/chat/completions` under that version.
4. Click **Save** (enabled only after changing something in the AI settings section; **Delete** is unavailable while **Custom** is selected).

The provider keys are hardcoded in `Services/AiProviderService.cs`. They are convenient for this local app but are visible in source and in the published EXE — treat them as non-secret and rotate them if exposed.

`Request JSON mode` is disabled automatically for Gemini because its OpenAI-compatible endpoint can reject `response_format`. OpenRouter and NVIDIA keep it enabled. The prompt still asks for JSON, and the app parses plain JSON responses.

For a local server such as Ollama, choose **Custom** and use a base URL like `http://localhost:11434/v1`; the API key can be left blank.

## Usage

- **Capture & Analyze** — the camera icon at the top right grabs the selected window and analyzes it immediately. Analysis runs in the background: the previous verdict and screenshots stay on screen, and you can still step through the analysis history with the arrows while the request is in flight. When the new analysis finishes it replaces the display straight away. Settings inputs are locked while it runs (history browsing and scrolling stay available), and the icon turns into a stop action (**Stop analysis** on hover) to cancel the in-flight request. While auto mode is active the camera icon brings the next capture forward instead; auto mode is stopped from its own icon. Closing the window exits by default; tick **Closing the window would minimize to tray instead of exiting** in Settings → General to hide the app to the tray instead, and use the tray icon's **Exit** to quit in that mode.
- **Auto mode** — the repeat icon at the top right. It can be started at any time, and while it runs the same icon stays pressed in (**Stop auto mode** on hover); click it again to stop auto mode and cancel any in-flight run. While the selected index's cash market is open (for example 09:30–12:00 and 13:00–16:00 HKT for the Hang Seng Index, Monday–Friday) it runs an analysis immediately, then repeats on the common **General** refresh interval (see **Newsfeed** above; with that interval at 0 it does not repeat — and when the market is already open it does not even start, showing “Auto mode needs a refresh interval — set one in General settings” in the status bar instead). Outside market hours it stays armed but does not capture or update automatically; the status bar instead counts down to the next market open, and the first capture runs when that market opens. While auto mode is on, every input is locked. Auto-mode captures are silent by default: the chart window is read through its window buffer and is never raised or focused, so the desktop does not flicker once a minute. When auto mode starts capturing, each target window is recorded and parked at the desktop edge with only a few pixels on screen (a fully off-screen window stops rendering, while the sliver keeps it painting), without activation; a minimized window is first shown maximized so it has a full-size layout. The windows stay there for the whole auto-mode session, so they remain active and keep painting and fetching new data between captures, and their exact previous placement and state (normal, maximized or minimized) is put back when auto mode stops or the app exits. If a window refuses to move, the buffer is resized by one pixel and back instead. Each snapshot then waits only the configured focus delay. When the selected item is a background browser tab, the app switches that tab, which repaints inside the parked window, and captures it. A capture that cannot produce a complete frame fails the run with a status message instead of stealing focus with a visible capture. Only “server busy” responses (rate limiting, capacity, gateway) are retried; a timeout or connection failure fails the run straight away, and a provider that reports exhausted quota or credits stops the run and turns auto mode off so it does not keep trying. A “server busy” response (rate limit, capacity, gateway) is retried with a growing wait, capped at 8 attempts or 10 minutes in total, after which the run fails with the provider's error.
- **Clear history** — removes all session history and saved captures.
- **Copy analysis / Save report** — the copy and save icons in the **AI verdict** header export the analysis currently displayed — including while stepping through history, they always use the entry at the history position. **Copy analysis** puts the full analysis on the clipboard as formatted text: capture time, model, strategy horizon, trend with confidence, reversal signal with probability and timeframe, signal bias, other possible signals, visible/decision timeframes, current price, indicators, support/resistance, every prediction scenario with its probability and each target's reach probability and reason, evidence, news context, rationale, recommendation and the risk note, ending with the not-financial-advice line. **Save report** opens a Save dialog (**Text report *.txt** — the same formatted text; **JSON report *.json** — the raw AI JSON only) with a timestamp-based default filename like `ChartAnalysis_2026-12-14_1430.txt`. The status bar confirms “Analysis copied.” / “Report saved to …”, and clipboard or file failures are reported there instead of crashing. Both buttons are disabled until an analysis exists.
- **Newsfeed** — the newspaper icon at the top right swaps the results area: the Captured images / AI verdict / Analysis details cards slide out to the left and the newsfeed view slides in from the right (click the icon again to slide back; its **Refresh** text button reloads all three columns at once and resets their scroll positions — news feed and heavyweights to the top, the calendar to the next upcoming event; the **Important** toggle beside it filters both the news feed and the economic calendar to important items only — highlighted in light gray — while pressed). The view rearranges as the window narrows (splitters draggable at every level): at full width it is **Economic calendar | News Feed | index heavyweights**; narrower it reorders to **Heavyweights | Calendar | News Feed**; narrower still, Heavyweights stacks over the Calendar in one column beside a full-height News Feed; at the smallest sizes each sector is its own row (Heavyweights, Calendar, News Feed), with each list scrolling inside its row. The calendar is **Economic calendar** (the full previous day through Sunday of this week, from FXEmpire/MQL5 with a **COMING UP** countdown banner, click an event to expand actual/expected/prior) and opens anchored on the most recent past event with the next upcoming event right below it; while the newsfeed view is open it auto-jumps to the new just-before-now item whenever an event's time passes. The **News Feed** is merged RSS headlines from CNBC, MarketWatch, NYT Business and Al Jazeera (last 24 hours, click a headline to expand it and open the article), and the **index heavyweights** are the list moved here from the former left sidebar. While the newsfeed view is open, the main status bar at the top shows the newsfeed status (updated time/headline & event counts, next calendar event, refresh interval) instead of the app status. All periodic refreshes share one interval — the **Refresh interval** in the **General** card at the top of the far-right ☰ **Settings** menu (default 60 seconds, 0 = no automatic refresh, minimum 10 seconds otherwise) drives auto-mode captures, heavyweight quote refreshes, and the news feed + calendar together, and applies immediately (persisted to `%AppData%\Newsfeed\settings.json` — the same file the standalone Newsfeed app used; the General card also holds minimise/close-to-tray and Windows autostart). With the interval at 0, auto mode still runs its first capture (and one at the next market open) but does not repeat. The app has a tray icon (right-click for Open ChartAnalysis / Capture & Analyze / Exit); minimising hides it to the tray by default, while closing exits unless close-to-tray is enabled in Settings — use the tray's **Exit** to quit.
- **Index heavyweights** — the list lives in the right-hand column of the newsfeed view. It lists up to the **100 heaviest constituents** of the selected index, heaviest first, and changes immediately when you pick a different **Market index** in **Settings → Capture & Analyze**. Indices with fewer than 100 constituents show all of them: the Dow Jones and Sensex have 30, and the CAC 40 and DAX have 40. The **Chg %** column shows delayed percentage changes from Tencent's quote feed for Hong Kong, US and mainland China listings; they load once at startup, then refresh on the common **General** refresh interval only while the selected market is open (plus on **Refresh**). Indices whose constituents are not covered by that feed (CAC 40, DAX, FTSE 100, KOSPI, Nikkei 225, S&P/ASX 200 and Sensex) still show the constituent list, with **—** for changes. The same heavyweight list is passed to the AI as text context alongside the chart and news so it can better judge the scenario targets. A **Change distribution** bar above the list shows how many quoted constituents fall into each bucket: **≤ -2%** uses the standard bear red, **-2% to 0%** a duller red, **0% to +2%** a duller green, and **≥ +2%** the standard bull green; exactly 0% is counted in the dull-green bucket. The bar is hidden when the selected index has no live change data. Click a stock **code** to open a panel over the results area with its daily OHLC history, volume, 20-day moving average and last-close line (available for Hong Kong, US and mainland China listings). Click another code to switch stocks, or the ✕ button (or Escape) to close the chart. Stepping through analysis history restores the heavyweights, change distribution and quote timestamp stored with that analysis, so the whole screen matches what was sent to the AI. Constituent lists are built-in snapshots. Update `Services/IndexCatalog.cs` when an index rebalances.

**Layout** keeps one 12px gap between blocks. Scrollbars are drawn over the content, so a scrollbar appearing never shifts the right edge of the cards. The results area uses the full window width (the heavyweight list is the right-hand column of the newsfeed view), and a daily chart opens over it when a stock code is clicked. The general, capture, news, options and AI settings live in the far-right ☰ **Settings** menu (General first, on top), which opens as a wide two-column panel expanding to the left so the forms stay visible without a tall scrolling column: **Captured images** and **AI verdict** sit side by side only when the results area is wide enough; on a narrower window or in a portrait (taller than wide) window the verdict stacks below the captured images.

**AI background context** — each analysis sends the chart screenshot plus text built from the data the app already acquires periodically: the heavyweight quote context, the latest news headlines (newest 25, time and headline only), and economic-calendar events that already have an actual value (12 most recent released, with actual/expected/prior; upcoming events are not sent). Relevant items are reported under **News context used**. There is no external news-window capture anymore; if the newsfeed/calendar have not loaded yet, the analysis simply goes out with whichever sections are available.

**Options** in **Settings** holds **Analysis strategy**, **Focus delay (ms)** — a slider from 0 to 1000 ms in steps of 100 (default `100`) — plus **Entry alert probability** — a slider from **Off** to **95%** in 5% steps (60%, 65%, … 95%, default `60%`) that flashes the taskbar whenever any bull or bear target in the latest analysis reaches that probability — and **Capture silently while auto mode runs** (on by default), which keeps auto-mode captures on the window-buffer path; clear it to use the visible, brought-to-front capture for auto mode as well. The focus delay is only a minimum wait: before shooting, the app also polls the window until its bounds have settled and two consecutive frames are nearly identical, so a window that is still repainting or loading after being brought forward is not captured too early (a blank frame is never accepted during the first 1.5 seconds; a permanently animated window is captured after 3 seconds). A manual capture brings the target window forward for the shot and temporarily swallows key presses and mouse-button/wheel input from the moment it is focused until the snapshot and window restore are complete, so a stray click or key press cannot change the captured image; the pointer itself stays free to move. Silent auto-mode captures never take focus, so they never freeze input; the chart window is parked at the desktop edge for the duration of auto mode and put back when it stops. Each snapshot then waits only the configured focus delay. The input freeze is capped at one focus delay for the single snapshot, and is released sooner if the capture finishes sooner. The strategy sets both the analysis horizon and the decision timeframe: **Scalping (<1 hour)** uses the lowest visible sub-hourly timeframe (e.g. `10m`), **Swing (<1 day)** uses the hourly chart (`1h`) — the default — and **Investing (1 day+)** uses the daily chart (`1D`) or higher. Changing the strategy leaves the entry alert probability unchanged. Capturing focuses the target window, waits for it to settle, and restores its previous state afterwards. When auto mode is running and this is not **Off**, the AI reports the numeric current price and bull/bear entry levels; if price comes within the chosen distance of either entry, the **ChartAnalysis taskbar button** is highlighted briefly to prompt action without restoring, maximizing or focusing the window (at most once per minute). The captured chart and news windows are left untouched and stay minimized if they were hidden. Each run captures the chart and then the news window — waiting for the focus delay plus the paint settle, and restoring the previous window state — so auto mode can run unattended in the background. The **Captured images** panel shows the chart and news captures side by side; click either image to open a full-screen preview. The preview toolbar can copy the image to the clipboard or save it as a PNG; click the background (or press Esc) to close it.

## What the AI returns

The chart may show one timeframe (e.g. a single `5m` panel) or several stacked panels (e.g. `1D`, `1h`, `10m`). The prompt asks the AI to list every readable label in `visibleTimeframes` and set `decisionTimeframe` according to the selected strategy — that timeframe drives the reversal prediction and the bull/bear scenario targets. With **Swing** selected, a `1D`/`1h`/`10m` chart uses the `1h` panel for the decision. If the preferred timeframe is not visible, reversals are flagged as warnings and targets as provisional.

The app requests a JSON object containing:

- current trend (bullish / bearish / sideways) + confidence, shown together in the verdict
- reversal signal and probability, assessed on the strategy decision timeframe in `reversalTimeframe`
- other possible bull/bear signals, including hidden divergences and strong momentum, with an overall signal bias — shown as badges in the verdict even when they conflict with the main reversal call
- strategy horizon, chart timeframe, and image/data quality
- visible indicators
- support and resistance levels
- major bull/bear scenarios in `predictions` (Reversal/Continuation Bull/Bear), each with a probability and up to two price targets
  - scenarios at or below 10% probability are omitted, and each target shows the estimated chance of reaching it
- concrete evidence from the chart
- news context used (when news capture is enabled)
- rationale, practical guidance, and a risk note

All parsed fields are displayed in **Analysis details**; the raw JSON response is no longer shown.

## Files

- Provider settings: beside the running EXE, `ChartAnalysis.json` (read at startup when present; created only when you save a provider in Settings). Newsfeed settings: `%AppData%\Newsfeed\settings.json`.
- No log or history files are created: the analysis history and captured screenshots are kept in RAM for the session only, and nothing is written under `%LOCALAPPDATA%\ChartAnalysis`. A PNG snapshot or a TXT/JSON analysis report is written only when you explicitly save one through its Save dialog.

For a normal build `ChartAnalysis.json` is in `bin\Debug\` or `bin\Release\`; for the single-file EXE it is in the same folder as `ChartAnalysis.exe`.

The API key is stored in the local settings file when **Remember API key** is checked. Do not share that file.

> This app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.
