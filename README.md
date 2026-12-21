# Chart Analysis AI

> **Screenshot → AI → verdict.** Captures a chart window (for example a browser showing an index chart), sends it to an OpenAI-compatible vision model, and turns it into a structured technical verdict with scenarios, a price ladder and market news context.

|  |  |
|---|---|
| 🎯 **Target** | A window showing a chart for a major index |
| 🤖 **Provider** | AppTemplate preset list (Anthropic, Baseten, Cerebras, Cloudflare, DeepSeek, Fireworks AI, Gemini, Groq, Mistral AI, Modal, Nvidia, OpenAI, OpenCode, OpenRouter, SiliconFlow, Together AI, Tokenharbor, Z.ai, Custom) |
| 📊 **Output** | Trend + reversal badges, Bull/Bear probability bar, 3-column price ladder, evidence & indicators, structured news context |
| 🪟 **Shell** | AppTemplate WPF shell: header actions, status bar, slide-out **Settings / AI / About** menu, card-based pages, tray, single instance, themes |

---

## Setup

### 1 · Pick the market index

`☰` → **Settings → CAPTURE & ANALYSIS → Market index** (default: **Hang Seng Index (HSI)**).

- Built-in indices include CAC 40, DAX, Dow Jones, FTSE 100, Hang Seng, KOSPI, Nasdaq 100, Nikkei 225, S&P 500, S&P/ASX 200, Sensex and Shanghai Composite.
- A browser window/tab whose title contains the index keyword is auto-selected, or pick one manually from **Target window** and click **Refresh**.

### 2 · Configure the AI provider

`☰` → **AI** tab. The **PROVIDER** card has **Provider**, **API base URL**, and **API key** (with **Show**); the **MODELS & CONNECTION** card has **Models**, **Refresh**, status text, and **Test connection**.

- Selecting a provider preset fills its OpenAI-compatible base URL: Anthropic, Baseten, Cerebras, Cloudflare (`{account_id}` placeholder), DeepSeek, Fireworks AI, Gemini, Groq, Mistral AI, Modal, Nvidia, OpenAI, OpenCode, OpenRouter, SiliconFlow, Together AI, Tokenharbor, Z.ai, and Custom (blank).
- Enter your API key, pick or type a model, or click **Refresh** to fetch `{base URL}/models`. **Test connection** verifies the endpoint and key.
- Provider changes are saved automatically in **`ChartAnalysis.json` beside the executable**. Keys are stored in that file — do not share it.
- **⟳ Restore defaults** in the AI footer resets the active provider to blank Custom (asks for confirmation first).

### 3 · Capture & Analyze

Use the **Capture & Analyze** button in the header. It is a single action button (not a mode): it never toggles/pushes down, and its fixed width allows the label to switch to **Stop** while an analysis is running without resizing the header.

---

## Shell & navigation

- **Header**: app icon/title/subtitle on the left; fixed-width **Capture & Analyze**, **Auto: Off/On**, **Newsfeed**, and **☰** buttons on the right. Buttons keep their size when labels/state change.
- **Status bar**: status dot + main status on the left; next-run countdown / newsfeed details on the right.
- **Menu**: the **☰** button slides in the right sidebar. It only opens the sidebar; choose a tab to open a page. Clicking the active tab closes its page. Clicking **☰** again retracts an open page first, then the menu.
  - **Settings** — STARTUP & WINDOW card (**Start with Windows**, **Minimize to tray on minimize**, **Minimize on close**, **Always on top**, **Theme** dropdown) and CAPTURE & ANALYSIS card (market index, target window, strategy, focus delay, entry alert, silent auto capture, automatic refresh).
  - **AI** — provider, connection and model controls in AppTemplate card layout.
  - **About** — version, description, disclaimer and developer information.
- The app never starts minimized; the window opens visible at its remembered/default size.
- Any button click in the header, banner, content, newsfeed or image viewer automatically closes an open menu (retracting an open page first).
- Mouse-only shell controls: Tab visits only dropdown and text-entry fields in each menu page. Esc closes an open dropdown, then an open page, then the menu; in the newsfeed it closes the stock chart/overlay before the view.
- **Restore defaults** uses a themed confirmation dialog (Enter confirms, Esc cancels).
- **Themes**: 18 built-in palettes via **Settings → Theme** (`Default` first). Switching themes applies immediately to all windows including the title bar; **Restore defaults** returns to `Default`.
- **Tray**: left-click/double-click restores the app; right-click has **Open Chart Analysis AI**, **Capture && Analyze**, and **Exit**. Minimize-to-tray shows a one-time balloon. **Minimize on close** hides to tray when minimize-to-tray is also enabled, otherwise minimizes to the taskbar.
- **Single instance**: a second launch activates the running window instead of starting another copy.
- **Window**: 1480 × 760 default, minimum 480 × 420, clamped to the current work area. Settings persist in indented `ChartAnalysis.json` next to the executable (legacy `ChartAnalysis.ini` migrates automatically).

---

## Auto mode

- **Auto: Off** shows a red dot; **Auto: On** shows a green dot and the button stays highlighted. The dot space is reserved so the button width never changes.
- Auto mode captures immediately when the market is open, then repeats on the shared refresh interval; when closed it waits and counts down to the next open.
- With **Automatic refresh = 0**, repeats are disabled (auto mode reports that an interval is needed).
- Settings inputs lock while auto mode runs. Clicking **Auto: On** stops auto mode and cancels any in-flight run; **Capture & Analyze** queues/brings the next capture forward.
- **Silent capture in auto mode** uses the window buffer and parks the target at the desktop edge without stealing focus, restoring its position on stop/exit.
- **Entry alert probability** flashes the taskbar when a returned bull/bear target's reach probability meets the threshold (at most once per 60 seconds).

---

## Captured chart, zoom, pan, history & viewer

- **History**: `‹` `›` buttons and position counter step through up to 100 in-session analyses (128 MB byte budget); history is RAM-only.
- **Zoom**: overlay zoom-out / zoom-in buttons zoom the captured chart from **1.0× to 3.0× in 0.25 steps**. A new capture/history selection resets zoom to 1.0×.
- **Panning**: when zoomed in, drag the captured chart to pan around the image; the cursor changes to a move cursor. A click without dragging still opens the full-screen viewer. Panning is clamped so the image stays within the preview.
- **Full-screen viewer**: fullscreen button or click preview opens the viewer; wheel/zoom buttons zoom 1.0×–3.0× and dragging pans when zoomed. Toolbar has **Copy image** and **Save as PNG…**. Click the background or press Esc to close.
- **Captured-chart header**: visible timeframes from the AI and a capture source/age badge (`Captured: … · 5m ago`).
- **Save report**: `.txt` formatted text or `.json` raw AI JSON.
- **Copy analysis**: full formatted verdict text.
- **View AI request & response**: non-modal window with **Input prompt**, **API response**, and **Copy chart** buttons; follows the current history position.

---

## AI verdict, price ladder, evidence & news context

Cards form the main content page. Captured chart and AI verdict sit side by side on wide windows and stack in long/narrow windows; lower cards similarly reflow.

- **CAPTURED CHART** — history navigation, Save, zoom/pan/fullscreen, visible timeframes, capture badge.
- **AI VERDICT** — confidence badge, request/response viewer and copy actions, large trend call, **Bull/Bear split** (normalized to 100, green/red two-segment bar, neutral `-` placeholder when unavailable), verdict badges (reversal + probability, reversal TF, chart TF, horizon, price, data quality), other possible signals, **AI Executive Insight**, **Recommendation**, **Risk Note**.
- **PRICE LADDER & SCENARIOS** — three-column rows: resistance/support label on the left, price in the centre, reach probability on the right (e.g. `Resistance 2   22,400.00   (40%)`), with a highlighted `▸ PRICE NOW` row. Uses AI `priceLadder`, then prediction targets, then support/resistance fallback; duplicate/current rows dropped; empty state `None returned.`
- **EVIDENCE & INDICATORS** — evidence bullets and wrapped indicator chips; empty lists show `None returned.`
- **NEWS CONTEXT** — structured news highlight (headline, summary, `Source · Age`), legacy `newsContext` fallback, or `No news context returned.`. **View Full Newsfeed** switches to the newsfeed view without changing the analysis/history.

---

## Newsfeed

The **Newsfeed** button slides the main results out and the newsfeed in; click again to return. In a **long/portrait view**, the three sections automatically stack as full-width cards in order — **Economic calendar**, **News feed**, **HSI heavyweights** — so text and scrollbars stay readable. Wide views keep them side by side with draggable splitters. Each section is an independent card on the app background, matching the main content page.

**Header controls**: **Updated HH:mm:ss local**, **Important only** (filters headlines; calendar is always important-G20; heavyweights unaffected), and **Refresh** (reloads all three sections, resets scroll).

- 🗓️ **Economic calendar** — previous day through Sunday (FXEmpire/MQL5), important G20 events, date separators, impact dots, **COMING UP** countdown banner; click/Enter expands details (impact, scheduled time, timing, actual/expected/prior, revisions). Actuals show green when beating forecast and red when missing. Opens near the most recent past event and auto-advances as events pass.
- 📰 **News feed** — merged RSS (CNBC, MarketWatch, NYT Business, Al Jazeera), last 24 hours, newest first. Important headlines highlighted; click/Enter expands summary/source/time and **Open article ↗**.
- 🏆 **HSI heavyweights** — see below.

### Index heavyweights, mini trends & daily chart

- Up to the 100 heaviest constituents for the selected index, heaviest first; updates when **Market index** changes.
- **Chg %** — delayed change from Tencent with Yahoo Finance and Stooq fallbacks; loads at startup and refreshes on the shared interval while the market is open. Uncovered indices show `-`.
- **Trend** — real sparkline from up to 30 recent daily closes, loaded lazily per realized row, coalesced/capped at four concurrent requests and cached for 10 minutes. Line colour follows direction.
- **Change distribution** — four colour-coded buckets: `≤ -2%` red, `-2%…0%` light red, `0%…+2%` light green, `≥ +2%` green.
- **Daily chart overlay** — click a stock code or sparkline to load historical daily OHLC + volume + 20-day MA; slides over Calendar + News while the heavyweights card stays visible. Close with `✕` or Esc; opening Settings/About does not close it. Only HK/US/mainland constituents have daily history; failures show in the overlay status line.
- A new analysis snapshots the heavyweight context sent to the AI; history browsing does not rewind live quotes.
- Constituent lists are built-in snapshots in `Services/IndexCatalog.cs`.

---

## What gets sent to the AI

Each analysis sends the chart screenshot plus text the app already has:

- Heavyweight quote context (same list as above)
- Latest 25 news headlines, time + headline only
- Released calendar events only — 12 most recent with actual/expected/prior (upcoming events are not sent)

The prompt asks the AI to copy any highlighted headline, source and age exactly from supplied items (or return null) and never invent news. If feeds have not loaded yet, the analysis proceeds with whatever sections are available.

---

## What the AI returns

The chart may show one timeframe or several stacked. The prompt asks the AI to list every readable label in `visibleTimeframes` and pick `decisionTimeframe` from the strategy. The app requests one JSON object:

| Field | Shown as |
|---|---|
| Trend (bullish/bearish/sideways) + confidence | Large verdict headline and confidence badge |
| Bull/bear probabilities | Bull/Bear labels and two-segment bar, normalized to 100; fallback to scenarios; neutral placeholder when unavailable |
| Reversal signal + probability + timeframe | Reversal badges |
| Other possible signals + bias | Signal badges |
| Strategy horizon, chart timeframe, price, data quality | Verdict badges |
| Visible chart timeframes | Captured chart header |
| Price ladder | Price Ladder card (label / price / probability columns) |
| Support/resistance levels | Ladder fallback and reports |
| Indicators and evidence | Evidence & Indicators card |
| Swing scenarios with probability + targets | Ladder/split/alert/report fallbacks; scenarios ≤ 10% omitted from reports/alerts |
| News highlight / `newsContext` | News Context card |
| Rationale, recommendation, risk note | AI Verdict card |
| Raw JSON / formatted text | Save report and Copy analysis |

Card placeholders (`None returned.`, `No news context returned.`, `No risk note returned.`) are used when fields are absent; values are never fabricated.

---

## Options (Settings → CAPTURE & ANALYSIS)

| Setting | What it does |
|---|---|
| **Analysis strategy** | Sets horizon + decision timeframe |
| **Focus delay (ms)** | Minimum wait 0–1000 ms in 100 ms steps (default 100); settle polling still applies |
| **Entry alert probability** | Slider Off, then 60% → 95% in 5-point steps (default 60%). Auto mode only |
| **Capture silently in auto mode** | On by default; clears auto mode's window-buffer capture to use visible brought-to-front captures |
| **Automatic refresh (seconds)** | Default 60, `0` = off, otherwise 10–86400; one interval drives auto-mode captures, quotes, news and calendar and applies immediately |

**Strategies**

| Strategy | Horizon | Decision timeframe |
|---|---|---|
| **Scalping** | < 1 hour | Lowest visible sub-hourly TF (e.g. `10m`) |
| **Swing** ⭐ default | < 1 day | Hourly chart (`1h`) |
| **Investing** | 1 day+ | Daily chart (`1D`) or higher |

---

## Build & tests

From the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet build ChartAnalysis.slnx -c Debug
dotnet test ChartAnalysis.slnx -c Debug
```

Release build produces a compressed, self-contained single-file win-x64 executable in `bin\Release\ChartAnalysis.exe` (intermediate output in `bin\Release\_build`):

```powershell
dotnet build ChartAnalysis.csproj -c Release
```

`dotnet test` runs the MSTest suite in `ChartAnalysis.Tests` (models, parsing, prompt/schema contracts, dashboard factory, trend cache, settings file, app info, auto-hide scrollbar behavior). The optional dependency-free checks in `ChartAnalysis.Tests/Program.cs` can be run with:

```powershell
dotnet run --project ChartAnalysis.Tests
```

> This app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.
