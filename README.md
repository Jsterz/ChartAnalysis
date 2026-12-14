# Chart Analysis AI

> **Screenshot → AI → verdict.** Captures a chart window (e.g. Firefox showing an index
> chart), sends it to an OpenAI-compatible vision API, and shows a structured
> bull/bear/reversal analysis with scenarios, targets, and news context.

|  |  |
|---|---|
| 🎯 **Target** | A window showing a chart for a major index |
| 🤖 **Provider** | Common providers prefilled (URL + model) - just paste your key; **Custom** for anything else |
| 📊 **Output** | Trend + reversal badges, prediction scenarios, support/resistance, evidence, recommendation |

---

## Setup

### 1 · Pick the market index

`☰` menu → **Settings → Capture & Analyze → Market index** (default: **Hang Seng Index (HSI)**).

- Alphabetical list of 12 major indices: CAC 40 · DAX · Dow Jones · FTSE 100 · Hang Seng · KOSPI · Nasdaq 100 · Nikkei 225 · S&P 500 · S&P/ASX 200 · Sensex · Shanghai Composite
- A browser window/tab whose title contains the index keyword is auto-selected - or pick manually with **Refresh**

### 2 · Pick a provider and paste your key

`☰` menu → **Settings → Provider**. Common providers are prefilled with their API base URL and a suggested vision model, so you only have to enter a key:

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

- Each prefilled provider starts with a suggested vision model (table above). To browse what your key can access, click **Refresh**: it queries `{base URL}/models` with the URL + key entered and lists every chat model returned (free or paid; obvious audio/text-only entries excluded). You can also type a model name directly.
- Versioned base URLs work: `https://api.z.ai/api/paas/v4/` → models from `/models`, chat at `/chat/completions` (handy under **Custom**).

### 4 · Save

- **Save** is enabled only after changing something in the AI settings section, and writes the provider (URL, key, model) to `ChartAnalysis.json`, so the next launch restores it. **Delete** removes a saved provider again and is enabled once one is saved.
- Requests ask the provider for JSON (`response_format: json_object`); the prompt also asks for JSON and plain JSON responses parse fine either way.

---

## Usage

### The main screen

```
┌──────────────────────────────┬──────────────────────────────┐
│  Captured images             │  AI verdict                  │
│  (chart screenshot)          │  [trend] [reversal] [TF …]   │
│                              │  summary text                │
├──────────────────────────────┴──────────────────────────────┤
│  Analysis details                                            │
│  Evidence · Indicators & levels · Prediction · News/rec.     │
└──────────────────────────────────────────────────────────────┘
```

- Wide window: **Captured images** and **AI verdict** sit side by side; narrow/portrait: verdict stacks below.
- 12 px gaps throughout; scrollbars overlay the content (never shift card widths).
- Click a captured image → full-screen preview (copy to clipboard / save PNG; Esc or click background to close).
- All settings live in the far-right `☰` **Settings** menu (General → Capture & Analyze → News → Options → AI), a wide two-column panel opening left.

### Capture & Analyze 📷

|  |  |
|---|---|
| **Trigger** | Camera icon, top right |
| **While running** | Previous verdict stays on screen; history arrows still work; settings inputs lock (history + scrolling stay live). Icon becomes **Stop analysis** (hover) to cancel. |
| **On finish** | New verdict replaces the display straight away |
| **With auto mode on** | Camera icon brings the next capture forward instead of starting a manual run |

- A manual capture brings the target window forward, waits for it to settle (bounds stable + two near-identical frames; blank frames rejected for the first 1.5 s, animated windows captured after 3 s), then restores it. Key/mouse input is briefly swallowed during the shot so a stray click can't change the image.
- Closing the window exits by default. Tick **Minimize to tray instead of exiting** (Settings → General) to hide to the tray instead; quit from the tray icon's **Exit**.

### Auto mode 🔁

|  |  |
|---|---|
| **Trigger** | Repeat icon, top right - stays pressed in while on (**Stop auto mode** on hover) |
| **Market open** | Captures immediately, then repeats on the **General refresh interval** |
| **Market closed** | Stays armed; status bar counts down to the next open; first capture runs at the open |
| **Interval = 0** | No repeats (and if the market is already open it won't even start - the status bar explains) |
| **While on** | Every input is locked; click the icon again to stop + cancel any in-flight run |

- Market hours e.g. HSI: 09:30–12:00 & 13:00–16:00 HKT, Mon–Fri.
- **Silent by default** (`Capture silently while auto mode runs`, on): the chart window is read via its window buffer - never raised or focused, so no flicker. Each target is parked at the desktop edge (a sliver stays on screen so it keeps painting) for the whole session and restored exactly (position/state) on stop/exit. Background browser tabs are switched inside the parked window. A capture that can't produce a complete frame fails with a status message instead of stealing focus.
- **Retries:** only "server busy" responses (429/503/gateways) retry, with growing waits, capped at **8 attempts or 10 minutes**. Timeouts/connection failures fail immediately. Exhausted quota/credits stops the run **and** turns auto mode off.

### History, copy & save

| Action | How |
|---|---|
| **Step through analyses** | `‹` `›` buttons in the AI verdict header |
| **Copy analysis** | Copy icon → full formatted text on the clipboard (see below) |
| **Save report** | Save icon → dialog: `*.txt` = formatted text, `*.json` = raw AI JSON; default name `ChartAnalysis_2026-12-14_1430.txt` |
| **Clear history** | Settings menu → removes all session history and saved captures |

- Copy/save always act on the entry at the current history position - they work while browsing older results and stay disabled until an analysis exists.
- Copied text includes: capture time · model · horizon · trend + confidence · reversal + probability + timeframe · signal bias · other signals · visible/decision TFs · price · indicators · support/resistance · every scenario with target probabilities & reasons · evidence · news context · rationale · recommendation · risk note · disclaimer line.
- Clipboard/file failures are reported in the status bar ("Analysis copied." / "Report saved to …") instead of crashing.

### Newsfeed 📰

Newspaper icon (top right) slides the results out and the newsfeed in; click again to slide back.

**Layout adapts to width** (splitters draggable at every level):

| Width | Order |
|---|---|
| Full | Economic calendar \| News Feed \| Heavyweights |
| Medium | Heavyweights \| Calendar \| News Feed |
| Narrow | Heavyweights stacked over Calendar, beside full-height News Feed |
| Smallest | One sector per row (each list scrolls inside its row) |

**The three columns**

- 🗓️ **Economic calendar** - previous day → Sunday this week (FXEmpire/MQL5), showing only important events from G20 countries (High impact, or a major release such as CPI/rate decisions/GDP/payrolls when only an unknown impact is supplied); rows are not highlighted since everything shown is important. **COMING UP** countdown banner; click an event to expand actual/expected/prior. Opens on the most recent past shown event (next upcoming right below) and auto-jumps as events pass. Once an actual is reported it shows **green** when it beats the expected value and **red** when it falls short (neutral when equal or unparseable).
- 📰 **News Feed** - merged RSS (CNBC, MarketWatch, NYT Business, Al Jazeera), last 24 h. Click a headline to expand + open the article.
- 🏆 **Index heavyweights** - see next section.

- **Refresh** reloads all three columns and resets scroll (news/heavyweights to top, calendar to next event).
- **Important** toggle filters the headlines to important items only (highlighted light grey while pressed). The calendar is always important-G20 only, so the toggle does not affect it.
- While open, the main status bar shows newsfeed status (updated time · headline/event counts · next event · interval) instead of app status.
- **One shared interval** - `Refresh interval` in Settings → General (default 60 s; `0` = off; otherwise ≥ 10 s) drives auto-mode captures, heavyweight quotes, news and calendar, and applies immediately. Persisted to `%AppData%\Newsfeed\settings.json` (the same file the standalone Newsfeed app used). The General card also holds minimise/close-to-tray and Windows autostart.
- Tray icon: right-click → Open ChartAnalysis / Capture & Analyze / Exit. Minimising hides to tray by default.

### Index heavyweights 🏆

- Right-hand column of the newsfeed: up to the **100 heaviest constituents**, heaviest first. Changes immediately when you pick a different **Market index**.
- Smaller indices show all: Dow Jones & Sensex = 30, CAC 40 & DAX = 40.
- **Chg %** = delayed % change (Tencent feed) for HK/US/mainland listings. Loads at startup, then refreshes on the shared interval **only while the selected market is open** (plus on Refresh). Uncovered indices (CAC 40, DAX, FTSE 100, KOSPI, Nikkei 225, S&P/ASX 200, Sensex) show `-`.
- **Change distribution** bar above the list counts quoted constituents per bucket - `≤ -2%` strong red · `-2%…0%` dull red · `0%…+2%` dull green (exactly 0% counts here) · `≥ +2%` strong green. Hidden when there's no live data.
- Click a stock **code** → daily OHLC + volume + 20-day MA + last-close panel over the results (HK/US/mainland only). Click another code to switch; `✕` or Esc closes.
- Stepping through history restores the heavyweights, distribution bar and quote timestamp stored with that analysis.
- Constituent lists are built-in snapshots - update `Services/IndexCatalog.cs` when an index rebalances.

### What gets sent to the AI 📤

Each analysis sends the chart screenshot **plus** text the app already has:

- Heavyweight quote context (same list as above)
- Latest news headlines - newest 25, time + headline only
- **Released** calendar events only - 12 most recent, with actual/expected/prior (upcoming events are not sent)

Relevant items are reported back under **News context used**. If the newsfeed/calendar haven't loaded yet, the analysis simply goes out with whatever sections are available.

### Options (Settings → Options)

| Setting | What it does |
|---|---|
| **Analysis strategy** | Sets horizon + decision timeframe (see table below) |
| **Focus delay (ms)** | Slider 0–1000, steps of 100 (default `100`). It's a *minimum* wait - the settle polling above still applies. |
| **Entry alert probability** | Slider Off → 95% in 5% steps (default `60%`). Flashes the taskbar when any bull/bear target reaches it. Changing strategy leaves this unchanged. |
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
| Current trend (bullish / bearish / sideways) + confidence | Verdict badge |
| Reversal signal + probability (on `reversalTimeframe`) | Verdict badge |
| Other possible signals (incl. hidden divergences, strong momentum) + overall bias | Signal badges - shown even when they conflict with the main call |
| Strategy horizon, chart timeframe, image/data quality | Verdict badges |
| Visible indicators | Analysis details |
| Support / resistance levels | Analysis details |
| Bull/bear scenarios (`predictions`: Reversal/Continuation Bull/Bear), each with probability + up to 2 targets | Prediction panel - scenarios ≤ 10% omitted; each target shows its reach probability |
| Concrete evidence from the chart | Analysis details |
| News context used (when news capture is enabled) | Analysis details |
| Rationale, practical guidance, risk note | Analysis details |

All parsed fields appear in **Analysis details**; the raw JSON is no longer shown inline (use **Save report → *.json** for it).

> This app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.
