# Chart Analysis AI

![Windows 10/11](https://img.shields.io/badge/Windows-10%2F11-0078D6?logo=windows&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Version](https://img.shields.io/badge/version-1.0-blue)

Capture a chart window, send the screenshot to an OpenAI-compatible vision AI, and read a structured verdict with trend, bull/bear split, price ladder, evidence and market news context.

## What you see

- **CAPTURED CHART**: the latest screenshot, zoom and pan controls, history arrows, and a save/export button.
- **AI VERDICT**: trend call, confidence, bull/bear bar, reversal signals, timeframes and a written insight.
- **PRICE LADDER**: resistance and support levels in three columns (level, price, chance of reaching it from the current price).
- **EVIDENCE & INDICATORS**: chart observations and indicator chips beside a news context card.
- **NEWSFEED**: economic calendar, news headlines and index heavyweights with sparklines and a daily chart overlay.

## Features

- Themed **Settings / AI / About** side menu with responsive cards
- 18 colour themes that apply immediately, including the window title bar
- Auto mode with market-hour scheduling, silent capture and taskbar entry alerts
- Provider presets, model refresh, connection test and automatic settings save
- System tray with restore, capture and exit actions
- Single instance: launching the app again brings the open window forward
- Session history with zoom/pan, fullscreen viewer, copy and export

## Quick start

1. Open `☰` -> **Settings** -> **CAPTURE & ANALYSIS** and choose your **Market index**. Pick the chart window from **Target window** and click **Refresh** if needed.
2. Open `☰` -> **AI**. Choose a provider, enter the API base URL and key, then pick a model or click **Refresh**. Use **Test connection** to check it.
3. Click **Capture & Analyze** in the header. The verdict and captured chart appear when the analysis finishes.
4. Turn on **Auto: On** to repeat captures while the market is open. The red dot means off, green means on.

Your settings and provider details are saved in `ChartAnalysis.json` next to the executable. Do not share that file because it can contain your API key.

## Controls

| Action | How |
|--------|-----|
| Open the menu | `☰` in the header |
| Close a page | Click its active tab, its close button, or press `Esc` |
| Close the menu | Click `☰` again or press `Esc` |
| Switch menu pages | Click **Settings**, **AI** or **About** |
| Zoom the captured chart | Zoom buttons over the preview, or mouse wheel in the fullscreen viewer |
| Pan a zoomed chart | Drag the image |
| Open the fullscreen viewer | Click the captured chart once, or click the fullscreen button |
| Restore from the tray | Left-click or double-click the tray icon |
| Tray menu | Right-click the tray icon for **Open**, **Capture & Analyze** or **Exit** |

Clicking a header or content button closes an open menu automatically. Only text boxes and dropdowns take keyboard focus.

## Settings

- **STARTUP & WINDOW**: Start with Windows, minimize to tray on minimize, minimize on close, always on top, and theme.
- **CAPTURE & ANALYSIS**: market index, target window, analysis strategy, focus delay, entry alert, silent auto capture and automatic refresh interval.
- **AI**: provider, API base URL, API key, model list, refresh, test connection and restore defaults.
- Changes are saved as you make them. **Restore defaults** asks for confirmation first.

The app opens normally on startup. With **Minimize to tray on minimize** enabled, minimizing hides the window in the notification area. With **Minimize on close** enabled, closing minimizes instead of exiting unless you exit from the tray.

## Requirements and limits

- Windows 10 or 11. The .NET 10 SDK is only needed to build; the Release `.exe` is self-contained.
- An OpenAI-compatible vision API key, or a local OpenAI-compatible endpoint such as Ollama.
- A visible chart window to capture. Browser tabs can be selected from the target window list.
- Internet access is needed for AI requests, news feeds, calendar events and live quotes.
- The app provides automated chart interpretation, not financial advice. Always verify levels and signals yourself.
