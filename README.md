# Chart Analysis AI

![Windows 10/11](https://img.shields.io/badge/Windows-10%2F11-0078D6?logo=windows&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Version](https://img.shields.io/badge/version-1.1-blue)

Live chart analysis with no window screenshotting: the app renders its own candlestick chart and sends that image to an OpenAI-compatible vision AI, then shows a structured verdict with trend, bull/bear split, price ladder, evidence and market news context.

## What you see

Three sections are switched with the radio tabs in the header:

- **Analysis**: the AI verdict (trend, confidence, bull/bear bar, reversal/timeframe/horizon/price/data-quality badges, signals, executive insight, recommendation and risk note), the price ladder and scenarios, evidence and indicators, news context, and a preview of the analyzed chart with zoom, pan, fullscreen, history arrows and a save report button.
- **Chart**: three live candlestick panes (Daily, Hourly and 5min) on the left and the heavyweight list on the right. The market index row (for example HSI, marked `★`) is always first and selected by default.
- **Newsfeed**: the economic calendar and news headlines only (last 24 hours, with an **Important only** filter; updates automatically on the refresh interval).

## Features

- **Chart panes**: Daily (3 months), Hourly (1 month) and 5min (1 day) fixed panes side by side on the Chart tab.
- **Indicators**: EMA / RSI / MACD toggles. The EMA overlay draws EMA 5/20/50/200 and volume; RSI is 14-period; MACD is 12, 26, 9.
- **Live chart**: updates on the single **Automatic refresh** interval from Settings while the selected market is open, with a **LIVE** badge when the quote is current. When the selected market is closed, the first load is cached and reused without automatic refresh; switching back to a previously loaded symbol or timeframe reuses the cached data, and automatic refresh resumes when the market opens.
- **Heavyweight list**: click a stock's code, sparkline or row to load that stock's chart. Rows show rank, stock, a trend sparkline and change %, with a down/up breadth summary (`N down M up`) and a change distribution bar above the list labelled `Change distribution of N constituents` (legend: `Below −2%`, `−2% to 0%`, `0% to 2%`, `Above 2%`).
- **Auto mode**: analyzes the rendered chart on schedule while the market is open. The dot on the button is red for off and green for on.
- **AI card**: one **REMOTE API** card with 18 provider presets (Anthropic through Z.ai) and **Custom** last, model refresh, connection test and automatic settings save. A local LLM (for example LocalAiServer at `http://localhost:8080/v1`) is configured by choosing **Custom**, typing its base URL and leaving the API key empty.
- **Themes**: Default, OLED, Midnight, Light, Nordic, Monochrome, Contrast, Cobalt, Crimson, Botanical, Solar, Espresso, Sepia, Amethyst, Citrus, Lagoon and Cyberpunk, applied immediately including the window title bar.
- **Tray**: right-click for **Open**, **Analyze** and **Exit**; left-click or double-click restores the window.
- **Single instance**: launching the app again brings the open window forward.
- **History**: session history of analyses with zoom/pan, fullscreen viewer, copy and export.
- Settings and provider details are saved in `ChartAnalysis.json` next to the executable. Do not share that file because it contains your API key.

## Quick start

1. Open `☰` -> **Settings** -> **ANALYSIS** and choose your **Market index** (HSI by default). Optionally pick an **Analysis strategy**, **Entry alert probability** and **Automatic refresh** interval (0 = off, minimum 10 seconds).
2. Open `☰` -> **AI**. In the **REMOTE API** card choose a provider, paste your API key, click **Refresh** to load models (or type a model name), then use **Test connection** to check it. For a local LLM such as LocalAiServer, choose **Custom**, type `http://localhost:8080/v1` as the base URL and leave the API key empty.
3. Switch to the **Chart** tab, pick indicators, and click a stock in the heavyweight list to load its chart. Turn on **Auto: On** or choose **Analyze** from the tray menu to render the current chart and send it to the AI. The verdict and analyzed chart appear in the **Analysis** tab.
4. Turn on **Auto: On** to repeat the analysis while the market is open. The dot on the button is red when off and green when on.

## Controls

| Action | How |
|--------|-----|
| Switch sections | Click **Analysis**, **Chart** or **Newsfeed** in the header, or press **Tab** (**Shift+Tab** reverses) |
| Run an analysis | Choose **Analyze** from the tray menu, or turn on **Auto: On** |
| Toggle Auto mode | Click **Auto: Off** / **Auto: On** in the header |
| Toggle indicators | Click **EMA**, **RSI** or **MACD** on the Chart tab |
| Load a stock's chart | Click its code, sparkline or row in the heavyweight list |
| Zoom the analyzed chart | Zoom buttons over the preview, or mouse wheel in the fullscreen viewer |
| Pan a zoomed analyzed chart | Drag the image |
| Open the fullscreen viewer | Click the analyzed chart once, or click the fullscreen button |
| Browse analysis history | Previous/next arrows in the ANALYZED CHART card |
| Save a report | Click **Save** in the ANALYZED CHART card |
| Open the menu | `☰` in the header |
| Close the menu or a panel | Click `☰` again, use the panel close button, or press `Esc` |
| Switch menu pages | Click **Settings**, **AI** or **About** |
| Restore from the tray | Left-click or double-click the tray icon |
| Tray menu | Right-click the tray icon for **Open**, **Analyze** or **Exit** |

Clicking a header or content button closes an open menu automatically. **Tab** switches sections (**Shift+Tab** reverses) except while typing in a text box, using a dropdown or dragging a slider. Only text boxes and dropdowns take keyboard focus.

## Settings

- **STARTUP & WINDOW**: Start with Windows, minimize to tray on minimize, minimize on close, always on top, and theme.
- **ANALYSIS**: market index, analysis strategy (Scalping, Swing or Investing), entry alert probability (Off or 60-95%), and automatic refresh interval (0 = off, minimum 10 seconds).
- **AI**: provider, API base URL, API key, model list, refresh, test connection and restore defaults.
- Changes are saved as you make them. **Restore defaults** asks for confirmation first.

The app opens normally on startup. With **Minimize to tray on minimize** enabled, minimizing hides the window in the notification area. With **Minimize on close** enabled, closing minimizes instead of exiting unless you exit from the tray.

## AI provider presets

The **REMOTE API** card lists these providers in order, with **Custom** always last:

| Provider | API base URL |
|----------|--------------|
| Anthropic | `https://api.anthropic.com/v1` |
| Baseten | `https://inference.baseten.co/v1` |
| Cerebras | `https://api.cerebras.ai/v1` |
| Cloudflare | `https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1` |
| DeepSeek | `https://api.deepseek.com/v1` |
| Fireworks AI | `https://api.fireworks.ai/inference/v1` |
| Gemini | `https://generativelanguage.googleapis.com/v1beta/openai` |
| Groq | `https://api.groq.com/openai/v1` |
| Mistral AI | `https://api.mistral.ai/v1` |
| Modal | `https://inference.us-west.modal.direct/v1` |
| Nvidia | `https://integrate.api.nvidia.com/v1` |
| OpenAI | `https://api.openai.com/v1` |
| OpenCode | `https://opencode.ai/inference/v1` |
| OpenRouter | `https://openrouter.ai/api/v1` |
| SiliconFlow | `https://api.siliconflow.com/v1` |
| Together AI | `https://api.together.xyz/v1` |
| Tokenharbor | `https://tokenharbor.ai/v1` |
| Z.ai | `https://api.z.ai/api/paas/v4` |
| Custom | Blank; type your own OpenAI-compatible base URL (for example `http://localhost:8080/v1`) |

For a local LLM, choose **Custom**, enter its base URL and leave the API key empty.

## Chart data sources (free)

All chart sources used by the app are keyless:

| Source | Used for | Notes |
|--------|----------|-------|
| Yahoo Finance | v8 chart REST for intraday 5m/15m/60m bars and 1d/1wk/1mo history | ~15-minute delayed HKEX data, no API key |
| Tencent | `qt.gtimg.cn` live quote plus `fqkline` and `mkline` REST history | Real-time-ish quotes, no API key |
| Stooq | Daily CSV fallback | No API key |

Each source fails over to the next when a request fails or returns too few bars.

Optional free-tier API providers you can add yourself (not wired by default):

| Provider | Data | Bars | Access | Free tier |
|----------|------|------|--------|-----------|
| iTick | Real-time | 1m/5m/15m/30m/1h/2h/4h | REST and WebSocket | Free plan for personal use and evaluation, lower rate limits |
| Infoway | Real-time | 1m/5m/15m/30m/1h/2h/4h | REST and WebSocket | Needs a free API key; supports HSI.HK |
| Yahoo Finance via `yfinance` | ~15-minute delayed | Python library | No API key | Rate-limited |
| TickDB | Real-time | 1m/3m/5m/15m/30m/1h+ | REST and WebSocket | Free tier: 7-day trial, 30 requests/min, selected symbols |

## News sources (free)

The app enables only these keyless RSS feeds (headlines from the last 24 hours, de-duplicated, at most 100 items):

| Feed | URL |
|------|-----|
| CNBC | `https://www.cnbc.com/id/100003114/device/rss/rss.html` |
| MarketWatch | `https://feeds.marketwatch.com/marketwatch/topstories/` |
| NYT Business | `https://rss.nytimes.com/services/xml/rss/nyt/Business.xml` |
| Al Jazeera | `https://www.aljazeera.com/xml/rss/all.xml` |
| Yahoo Finance | `https://finance.yahoo.com/news/rssindex` |
| BBC Business | `https://feeds.bbci.co.uk/news/business/rss.xml` |
| Investing.com | `https://www.investing.com/rss/news.rss` |
| Seeking Alpha | `https://seekingalpha.com/market_currents.xml` |
| Nasdaq | `https://www.nasdaq.com/feed/rssoutbound?category=Markets` |
| Google News Business | `https://news.google.com/rss/search?q=business+when:1d&hl=en-US&gl=US&ceid=US:en` |
| Google News Hang Seng | `https://news.google.com/rss/search?q=%22Hang+Seng%22+OR+%22Hong+Kong+stocks%22+when:1d&hl=en-US&gl=US&ceid=US:en` |

Free news APIs not wired by default (each requires a free-tier API key):

| API | Notes |
|-----|-------|
| Finnhub | Free-tier API key required |
| NewsAPI.org | Free-tier API key required |
| Marketaux | Free-tier API key required |
| GNews | Free-tier API key required |
| Alpha Vantage News & Sentiment | Free-tier API key required |
| Currents | Free-tier API key required |
| Mediastack | Free-tier API key required |

Only the keyless RSS feeds above are enabled.

## Requirements and limits

- Windows 10 or 11. The .NET 10 SDK is only needed to build; the Release `.exe` is self-contained.
- No visible chart window is needed; the app renders its own chart. An OpenAI-compatible vision AI key (or a local endpoint such as LocalAiServer) is required.
- Internet access is needed for chart data, AI requests, news feeds and calendar events.
- Free data sources can change or rate-limit over time; each chart source fails over to the next.
- The app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.
