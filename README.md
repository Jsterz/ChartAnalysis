# Chart Analysis AI

> **Screenshot → AI → verdict.** Captures a chart window (e.g. Firefox showing an index
> chart), sends it to an OpenAI-compatible vision API, and shows a structured
> bull/bear/reversal analysis with scenarios, targets, and news context.

|  |  |
|---|---|
| 🎯 **Target** | A window showing a chart for a major index |
| 🤖 **Provider** | Common providers prefilled (URL + model) - just paste your key; **Custom** for anything else |
| 📊 **Output** | Trend + reversal badges, Bull/Bear probability bar, price ladder, evidence & indicators, structured news context |

---

## Setup

### 1 · Pick the market index

`☰` → **Settings → Capture & Analyze → Market index** (default: **Hang Seng Index (HSI)**).

- Alphabetical list of 12 major indices: CAC 40 · DAX · Dow Jones · FTSE 100 · Hang Seng · KOSPI · Nasdaq 100 · Nikkei 225 · S&P 500 · S&P/ASX 200 · Sensex · Shanghai Composite
- A browser window/tab whose title contains the index keyword is auto-selected - or pick manually from the target-window list and click **Refresh**

### 2 · Pick a provider and paste your key

`☰` → **Settings → AI settings**. Common providers are prefilled with their API base URL and a suggested vision model, so you only have to enter a key:

| Provider | Prefilled base URL | Suggested model |
|---|---|---|
| **Anthropic** | `https://api.anthropic.com/v1` | `claude-sonnet-4-5` |
| **Gemini** | `https://generativelanguage.googleapis.com/v1beta/openai` | `gemini-2.5-flash` |
| **Groq** | `https://api.groq.com/openai/v1` | `meta-llama/llama-4-scout-17b-16e-instruct` |
| **Mistral** | `https://api.mistral.ai/v1` | `mistral-small-latest` |
| **Nvidia** | `https://integrate.api.nvidia.com/v1` | `meta/llama-3.2-11b-vision-instruct` |
| **OpenAI** | `https://api.openai.com/v1` | `gpt-4o-mini` |
| **OpenRouter** | `https://openrouter.ai/api/v1` | `openrouter/free` |
| **Together** | `https://api.together.xyz/v1` | `meta-llama/Llama-3.2-11B-Vision-Instruct` |
| **Custom** | (blank - you enter it) | (you enter it) |

- Select a provider, paste your **API key**, done. **Custom** (always last) covers anything else, e.g. a local Ollama server at `http://localhost:11434/v1` (key may be left blank there).
- To keep the key for next time: **Save** (step 4). Saved keys/models persist in `ChartAnalysis.json` beside the EXE and override the prefilled entry - don't share that file.
- **Delete** removes a saved entry again (enabled once saved).

### 3 · Pick the model

- Each prefilled provider starts with a suggested vision model (table above). To browse what your key can access, click **Refresh**: it queries `{base URL}/models` with the URL + key entered and lists every chat model returned (free or paid; text-output models are kept, only non-text-output ones such as audio-only are excluded). You can also type a model name directly.
- Versioned base URLs work: `https://api.z.ai/api/paas/v4/` → models from `/models`, chat at `/chat/completions` (handy under **Custom**).

### 4 · Save

- **Save** is enabled only after changing something in the AI settings section, and writes the provider (URL, key, model) to `ChartAnalysis.json`, so the next launch restores it. **Delete** removes a saved provider again and is enabled once one is saved.
- Requests ask the provider for JSON (`response_format: json_object`); the prompt also asks for JSON and plain JSON responses parse fine either way.

---

## Usage

### Analysis header

Every view starts with a borderless **Analysis** header:

- Left: the **Analysis** title with a green status dot, then the live status line - app status, the auto-mode **Next run** countdown (or next market-open countdown), and the **AI timeout** countdown while a request is in flight.
- Right, in order:
  - **Capture & Analyze** - the blue primary action. Runs a capture + analysis; while a run is active its tooltip becomes **Stop analysis** and clicking it cancels the run.
  - **Auto: Off / Auto: On** - starts or stops auto mode. While on, the label reads **Auto: On**, a green dot appears, the button stays highlighted, and its tooltip becomes **Stop auto mode**.
  - **Newsfeed** - swaps the results view for the three-column newsfeed (see below).
  - **☰** - opens the right-hand Settings / About drawer.
- When the newsfeed view is open, the header subtitle switches from app status to newsfeed status (last update time · headline/event counts · next event · refresh interval).
- The layout is responsive: Captured chart and AI verdict share one row on wide windows and stack on narrow ones; the Price Ladder, Evidence & Indicators and News Context cards sit side by side on wide windows and stack on narrow ones.

### Capture & Analyze 📷

|  |  |
|---|---|
| **Trigger** | **Capture & Analyze** button, top right |
| **While running** | Previous verdict stays on screen; history arrows still work; settings inputs lock (history + scrolling stay live). Button becomes **Stop analysis** (hover) to cancel. |
| **On finish** | New verdict and captured chart replace the display straight away; the new entry is appended to session history |
| **With auto mode on** | The button brings the next capture forward instead of starting a manual run (if an analysis is already running, the capture is queued to run right after it) |

- A manual capture brings the target window forward, waits for it to settle (bounds stable + two near-identical frames; blank frames rejected for the first 1.5 s, animated windows captured after 3 s), then restores it. Key/mouse input is briefly swallowed during the shot so a stray click can't change the image.
- Closing the window exits by default. Tick **Closing the window would minimize to tray instead of exiting** (Settings → General) to hide to the tray instead; quit from the tray icon's **Exit**. **Minimize app to tray when the window is minimized** is on by default.

### Auto mode 🔁

|  |  |
|---|---|
| **Trigger** | **Auto: Off** button, top right - changes to **Auto: On** with a green dot and stays highlighted while on (**Stop auto mode** on hover) |
| **Market open** | Captures immediately, then repeats on the **General refresh interval** |
| **Market closed** | Stays armed; status line counts down to the next open; first capture runs at the open |
| **Interval = 0** | No repeats. If the market is already open, auto mode does not start and the status bar asks for a refresh interval in General settings |
| **While on** | Settings inputs lock; clicking **Auto: On** stops auto mode + cancels any in-flight run; **Capture & Analyze** queues/brings the next capture forward |

- Market hours e.g. HSI: 09:30–12:00 & 13:00–16:00 HKT, Mon–Fri.
- **Silent by default** (`Capture silently while auto mode runs`, on): the chart window is read via its window buffer - never raised or focused, so no flicker. Each target is parked at the desktop edge (a sliver stays on screen so it keeps painting) for the whole session and restored exactly (position/state) on stop/exit. Background browser tabs are switched inside the parked window. A capture that can't produce a complete frame fails with a status message instead of stealing focus.
- **Retries:** only transient HTTP statuses (408/429/500/502/503/504) retry, with growing waits, capped at **8 attempts or 10 minutes**. Timeouts/connection failures fail immediately. Exhausted quota/credits stops the run **and** turns auto mode off.
- **Entry alert** (Options → Entry alert probability, auto mode only): flashes the taskbar when a returned bull/bear scenario target's reach probability reaches the threshold (at most once per 60 seconds).

### Captured chart, history, copy & save

| Action | How |
|---|---|
| **Step through analyses** | `‹` `›` buttons in the **CAPTURED CHART** header, with a `1 of 1` position counter; each button disables at its end |
| **Zoom** | Zoom out / zoom in buttons overlaid top-right on the preview - **1.0× to 3.0× in 0.25 steps**; disabled at the limits and reset to 1.0× on each new capture/history selection |
| **Fullscreen** | Fullscreen button on the preview (or click the preview image) opens the full-screen viewer with **Copy image** and **Save as PNG…**; click the background or press Esc to close |
| **Save report** | **Save** button in the captured chart header → dialog: `*.txt` = formatted text, `*.json` = raw AI JSON; default name `ChartAnalysis_2026-12-14_1430.txt` |
| **Copy analysis** | Copy icon in the **AI VERDICT** header → full formatted text on the clipboard |
| **View AI request & response** | Prompt/response icon in the **AI VERDICT** header opens a non-modal window with two read-only viewers (**Input prompt** and **API response**, each with a **Copy** button) plus a **Copy chart** button that copies the captured chart PNG to the clipboard; it follows the current history position |

- The captured chart header also shows the visible timeframes the AI identified (e.g. `1D / 1h / 10m`), and a badge on the preview shows capture source and age (`Captured: … · 5m ago`).
- Copy/save always act on the entry at the current history position - they work while browsing older results and stay disabled until an analysis exists.
- History is kept in RAM only for the session and is cleared when the app exits; stepping through history changes the main analysis screen only (the live heavyweight quotes keep updating).
- Copied text includes: capture time · model · strategy/horizon · trend + confidence · bull/bear split · reversal + probability + timeframe · signal bias · other signals · visible/decision TFs · price · price ladder · indicators · support/resistance · every prediction scenario >10% with target probabilities & reasons · evidence · structured news highlight + news context · rationale · recommendation · risk note · disclaimer line.
- Clipboard/file failures are reported in the status bar ("Analysis copied." / "Report saved to …") instead of crashing.

### AI verdict, price ladder, evidence & news context

The main screen is built from cards:

- **CAPTURED CHART** - history navigation, Save, zoom/fullscreen preview, visible timeframes, capture badge.
- **AI VERDICT** - confidence badge, raw request/response viewer and copy icon, the large trend call, a **Bull/Bear probability split** (labels plus one green/red two-segment bar; both sides are normalized to total 100, one supplied side implies the other, and if only prediction scenarios exist they are summed per side; with no usable evidence the labels show `-` and the bar stays neutral grey), verdict badges (reversal signal + probability, reversal timeframe, chart timeframe, horizon, price, data quality), **other possible signals** badges, **AI Executive Insight**, **Recommendation** and **Risk Note**.
- **PRICE LADDER & SCENARIOS** - rows sorted top-down around the current price: nearest resistance levels above in blue, a highlighted `▸ PRICE NOW` row, and nearest support levels below in red; each row shows its label, price and reach probability when supplied. Uses the AI's `priceLadder` first, then falls back to prediction target prices and finally support/resistance strings; duplicate/current rows are dropped and nothing is invented. When a current price is available the `▸ PRICE NOW` row is always shown; only when there is no current price and no levels does the card show `None returned.`
- **EVIDENCE & INDICATORS** - **Evidence** as bullet points and **Indicators** as wrapped chips; each empty list shows `None returned.`
- **NEWS CONTEXT** - the AI's structured **News Highlight**: bold headline, summary (or the legacy `newsContext` text when no summary was supplied), and a `Source · Age` line only from supplied values. Without a structured headline the legacy `newsContext` is shown alone; when both are empty the card says `No news context returned.` instead of fabricating a story. **View Full Newsfeed** switches to the newsfeed view without changing the displayed analysis or history position.

### Newsfeed 📰

The **Newsfeed** button slides the main results out to the left and the newsfeed in from the right; click it again to slide back. While open, the main status bar shows newsfeed status (updated time · headline/event counts · next event · interval) instead of app status.

**Header controls**

- **Updated HH:mm:ss local** - time of the last successful refresh.
- **Important only** - toggle; highlighted and pressed-in while active. Filters the news headlines to important items only (the count pill shows `N of M headlines`), resets the news list to the top and repositions the calendar. The calendar is always important-G20 only, so the toggle does not affect it; heavyweights are not filtered.
- **Refresh** - reloads all three columns (news, calendar, heavyweight quotes) and resets their scroll (news to top, calendar to the next event, heavyweights to top).

**The three columns**

- 🗓️ **Economic calendar** - previous day → Sunday this week (FXEmpire/MQL5), showing only important events from G20 countries (High impact, or a major release such as CPI/rate decisions/GDP/payrolls when only an unknown impact is supplied). Shows date separators, impact dots, and highlights the next upcoming event with a **COMING UP** countdown banner. Click an event (or press Enter) to expand its full details: impact, scheduled time, timing/status, actual/expected/prior and any revision. Opens on the most recent past shown event (next upcoming right below) and auto-jumps as events pass. Once an actual is reported it shows **green** when it beats the expected value and **red** when it falls short (neutral when equal or unparseable).
- 📰 **News Feed** - merged RSS (CNBC, MarketWatch, NYT Business, Al Jazeera), last 24 h, newest first. Important headlines are highlighted. Click a headline (or press Enter) to expand its summary, source and published time, plus **Open article ↗** to open it in the browser.
- 🏆 **Index heavyweights** - see next section.

The three cards stay side by side with draggable splitters on wide windows and rearrange/stack on narrower windows without losing scroll position or expanded rows.

### Index heavyweights, mini trends & daily chart 🏆

- Right-hand column of the newsfeed: up to the **100 heaviest constituents**, heaviest first. Changes immediately when you pick a different **Market index**.
- Smaller indices show all: Dow Jones & Sensex = 30, CAC 40 & DAX = 40.
- **Chg %** = delayed % change for HK/US/mainland listings, fetched from Tencent with Yahoo Finance and Stooq fallbacks when the primary feed fails. Loads at startup, then refreshes on the shared interval **only while the selected market is open** (plus on Refresh). Uncovered indices (CAC 40, DAX, FTSE 100, KOSPI, Nikkei 225, S&P/ASX 200, Sensex) show `-`.
- **Mini trends** - the **Trend** column draws a real sparkline from up to **30 recent daily closing prices**, loaded lazily only when a heavyweight row is realized (the list is virtualized), never placeholder or fabricated data. Requests are coalesced per symbol into a single fetch, capped at four concurrent fetches, and successful results are cached for **10 minutes**; failed or empty history leaves that row's sparkline blank and the next row load retries. The line colour follows the row's change direction (green/red/dull variants, neutral grey when unquoted).
- **Change distribution** bar above the list counts quoted constituents per bucket - `≤ -2%` strong red · `-2%…0%` dull red · `0%…+2%` dull green (exactly 0% counts here) · `≥ +2%` strong green. Hidden when there's no live data.
- **Daily chart overlay** - click a stock **code** or its **trend sparkline** to open the historical daily chart. The overlay lives inside the newsfeed columns and, in the wide layout, slides in from the right over **Calendar + News** while the **Index heavyweights** column stays visible and interactive. It shows the stock name and code, "Historical daily OHLC · last 180 trading sessions", a last-session stats line (date, close, change, range, MA20) and a daily OHLC + volume + 20-day MA chart. Close it with the top-right `✕` or **Esc** (it slides back out); closing the newsfeed closes it immediately, and opening Settings/About does not close it. Selecting another stock's code or trend while it is open updates the title, stats and history in place without replaying the slide; only the latest selection's history request can render. Daily history is available for Hong Kong, US and mainland China constituents only - other indices show an unavailable message; the service tries Tencent first, then Yahoo Finance and Stooq before reporting failure, requests time out after 15 seconds, and failures are shown in the overlay's status line (click again to retry).
- A new analysis snapshots the heavyweights sent to the AI and shows that snapshot when the analysis completes; stepping through history does not rewind the live heavyweight quotes.
- Constituent lists are built-in snapshots - update `Services/IndexCatalog.cs` when an index rebalances.

### Settings & About drawer

Click **☰** to slide in the full-height right drawer (up to 760 px wide over a dimming backdrop). It opens on its root **MENU** page with **Settings** and **About** entries; picking one swaps the drawer content to that page and its **Back** button returns to the root page. Clicking **☰** again, clicking the backdrop, or pressing **Esc** closes the drawer (Esc closes the fullscreen viewer first, then the daily chart, then the drawer, then the newsfeed). Opening the drawer over the newsfeed keeps the newsfeed open underneath.

**Settings page** - cards arranged in a fixed two-column grid (only the drawer width is responsive):

- **General** - Behavior: **Minimize app to tray when the window is minimized** (on by default), **Closing the window would minimize to tray instead of exiting** (off by default), **Automatically start app on Windows startup** (off by default); the tray icon is always available (right-click → Open ChartAnalysis / Capture & Analyze / Exit). Automatic refresh: **Refresh interval (seconds)** (default `60`, `0` = off, otherwise between 10 and 86400). Press Enter to apply (an invalid value shows an error and keeps focus); leaving the field applies a valid value and reverts an invalid one to the saved interval. One shared interval drives auto-mode captures, heavyweight quotes, news and calendar refreshes and applies immediately; it persists with the saved AI providers in `ChartAnalysis.json` beside the EXE (no settings are written under `%AppData%`).
- **Capture & Analyze** - **Market index** and the target-window dropdown with **Refresh**.
- **Options** - **Analysis strategy**, **Focus delay**, **Capture silently while auto mode runs** and **Entry alert probability (auto mode only)** (see the Options table below).
- **AI settings** - **Provider** (prefilled or Custom), **API base URL**, **API key**, **Models** with **Refresh**, status line, **Delete** (enabled once saved) and **Save** (enabled only when the AI settings differ from the last saved values; writes `ChartAnalysis.json` beside the EXE).

**About page** - shows **Chart Analysis AI**, the version (**`v0.1`**, derived from the assembly version `0.1.0`), a **What it does** card describing the screenshot → AI → verdict workflow, and the **Disclaimer** card ("This app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.").

### Scrollbars

All scrollbars in the app (main results, Settings and About pages, newsfeed lists, combo-box dropdowns and the AI request/response viewer) are slim **overlay scrollbars** that float over the content instead of reserving width, so showing them never shifts cards or text. They are hidden at idle and appear only while actually scrolling (mouse wheel, keyboard, or dragging the thumb), then hide again **700 ms** after the last offset change; while a thumb is held down, hiding is postponed until it is released.

### What gets sent to the AI 📤

Each analysis sends the chart screenshot **plus** text the app already has:

- Heavyweight quote context (same list as above)
- Latest news headlines - newest 25, time + headline only
- **Released** calendar events only - 12 most recent, with actual/expected/prior (upcoming events are not sent)

The prompt asks the AI to copy any highlighted headline, source and age exactly from these supplied items (or return null) and never invent news. The result is shown in the **NEWS CONTEXT** card as a structured highlight plus the legacy `newsContext` note. If the newsfeed/calendar haven't loaded yet, the analysis simply goes out with whatever sections are available.

### Options (Settings → Options)

| Setting | What it does |
|---|---|
| **Analysis strategy** | Sets horizon + decision timeframe (see table below) |
| **Focus delay (ms)** | Slider 0–1000, steps of 100 (default `100`). It's a *minimum* wait - the settle polling above still applies. |
| **Entry alert probability** | Slider Off, then 60% → 95% in 5-point steps (default `60%`). Auto mode only: flashes the taskbar when any returned bull/bear target reaches it (at most once per 60 s). Changing strategy leaves this unchanged. |
| **Capture silently while auto mode runs** | On by default (see Auto mode). Clear it for visible brought-to-front captures. |

**Strategies**

| Strategy | Horizon | Decision timeframe |
|---|---|---|
| **Scalping** | < 1 hour | Lowest visible sub-hourly TF (e.g. `10m`) |
| **Swing** ⭐ default | < 1 day | Hourly chart (`1h`) |
| **Investing** | 1 day+ | Daily chart (`1D`) or higher |

---

## What the AI returns

The chart may show one timeframe (`5m`) or several stacked (`1D` / `1h` / `10m`). The prompt asks the AI to list every readable label in `visibleTimeframes` and pick `decisionTimeframe` from the strategy - that drives the reversal call and scenario targets. E.g. with **Swing**, a `1D/1h/10m` chart is decided on the `1h` panel. If the preferred timeframe isn't visible, reversals are flagged as warnings and targets as provisional.

The app requests one JSON object:

| Field | Shown as |
|---|---|
| Current trend (bullish / bearish / sideways) + confidence | Large verdict headline and confidence badge |
| Bull/bear probabilities (`bullProbability`, `bearProbability`) | Bull/Bear labels and the two-segment probability bar - normalized to total 100; one side implies the other; falls back to summing bull/bear prediction scenarios; placeholder `-`/neutral grey when nothing usable is returned |
| Reversal signal + probability (on `reversalTimeframe`) | Reversal verdict badge (with probability) and Reversal TF badge |
| Other possible signals (incl. hidden divergences, strong momentum) + overall bias | Signal badges - shown even when they conflict with the main call |
| Strategy horizon, chart timeframe, current price, data quality | Verdict badges |
| Visible chart timeframes | Captured chart header, next to **CAPTURED CHART** |
| Price ladder (`priceLadder`: nearest levels above/below with label, side, probability) | **PRICE LADDER & SCENARIOS** card - nearest two resistances (blue) and two supports (red) plus the highlighted `PRICE NOW` row; falls back to prediction target prices, then support/resistance strings; duplicate/current rows dropped, never invented |
| Support / resistance levels | Price-ladder fallback and copied/saved reports |
| Visible indicators | **INDICATORS** chips in the Evidence & Indicators card |
| Concrete evidence from the chart | **EVIDENCE** bullets in the Evidence & Indicators card |
| Swing scenarios (`predictions`: Reversal/Continuation Bull/Bear), each with probability + up to 2 targets | Feed the price-ladder and bull/bear-split fallbacks, the entry alert and the report; scenarios ≤ 10% are omitted from the report and alerts. The main screen's **PRICE LADDER & SCENARIOS** card replaces the old separate prediction panel |
| Structured news highlight (`newsHighlight`: headline, source, age, summary) | **NEWS CONTEXT** card - bold headline, summary/fallback body and `Source · Age` only from supplied values; `newsContext` alone if no structured headline; neutral placeholder when empty |
| News context note (`newsContext`) | Summary fallback in the **NEWS CONTEXT** card, and the report's legacy news section |
| AI Executive Insight (`rationale`), `recommendation`, `riskNote` | **AI EXECUTIVE INSIGHT**, **RECOMMENDATION** and **RISK NOTE** sections in the AI Verdict card |

Card placeholders (`None returned.` / `No news context returned.` / `No risk note returned.`) are used whenever a field is absent - levels, probabilities and headlines are never fabricated. The raw AI JSON is no longer shown inline (use **Save report → *.json** for it); all parsed fields appear in the cards above and in **Copy analysis** / **Save report → *.txt**.

---

## Build & tests

From the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet build ChartAnalysis.slnx -c Debug
dotnet test ChartAnalysis.slnx -c Debug
```

`dotnet test` builds the solution and runs the MSTest suite in `ChartAnalysis.Tests` (models, parsing, prompt/schema contracts, dashboard factory, trend cache, app info and auto-hide scrollbar behavior).

The original dependency-free console checks in `ChartAnalysis.Tests/Program.cs` can still be run directly if you want them without the test runner (optional):

```powershell
dotnet run --project ChartAnalysis.Tests
```

> This app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.
