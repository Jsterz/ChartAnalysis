# PLAN.md — Chart Analysis AI Planned Changes

Based on the UI screenshots (main Analysis window, menu drawer open, About page), here is the implementation plan for all 8 requested changes. This is a plan only — no implementation has been performed yet.

---

## Change 1: CAPTURED CHART and AI VERDICT equal width

### Current state
- `MainWindow.xaml` line ~690: `PreviewColumn Width="3*"`, `VerdictColumn Width="2*"`
- `UpdateResponsiveLayout()` (MainWindow.xaml.cs lines 291-327) manages the switch between side-by-side and stacked layouts.
- CAPTURED CHART is wider than AI VERDICT; the layout feels unbalanced.

### Desired state
- CAPTURED CHART and AI VERDICT columns both get `1*` (equal width) in side-by-side mode.
- All surrounding layout logic (margins, card placements, responsive breakpoints) stays the same.

### Files to touch
- `MainWindow.xaml` — `PreviewColumn` / `VerdictColumn` GridLength values
- `MainWindow.xaml.cs` — `UpdateResponsiveLayout()` grid assignments

---

## Change 2: PRICE LADDER card — add max acceptable pullback and target price

### Current state
- `PriceLadderLevel` model (Models/PriceLadderLevel.cs): `Price`, `Label`, `Side`, `Probability`, `Reason`
- XAML `PriceLadderList` ItemTemplate (lines ~948-1000): shows chevron, label, price, probability — no pullback or target fields.

### Desired state
- Layout example per request: `20000 RESISTANCE 2 (20%) 21000`, `20250 RESISTANCE 2 (45%) 22500` — i.e. each row shows price, side/level, probability, and a target price.
- Two new fields on `PriceLadderLevel`: `TargetPrice` (decimal?) and `PullbackPercent` (double?).
- Row template gains two extra columns: pullback percentage in parentheses after the level label, and the target price at the end.

### Files to touch
- `Models/PriceLadderLevel.cs` — add `TargetPrice` and `PullbackPercent` properties
- `MainWindow.xaml` — PriceLadder row DataTemplate: add columns for pullback % and target price
- `MainWindow.xaml.cs` — any code that constructs `PriceLadderLevel` instances needs to populate the new fields (AI response parsing side)
- AI analysis service (if it builds these levels) — populate pullback/target from AI output

---

## Change 3: Snapshot clicked — same buttons (zoom in/out/expand) + mouse scroll zoom

### Current state
- Clicking the captured chart preview opens `ImageViewerLayer` (FullscreenPreviewButton / PreviewImage click → `OpenPreviewImageViewer`)
- `ImageViewerLayer` XAML (lines ~2150-2178): toolbar has "Copy image" and "Save as PNG…" buttons only. No zoom in/out/expand buttons. The `FullScreenImage` has `IsHitTestVisible="False"`.
- Chart zoom exists on the main preview surface (ZoomIn/ZoomOut/Fullscreen buttons at lines ~776-800) using `ChartZoomTransform` ScaleTransform.
- No mouse-wheel handling on the preview image or fullscreen viewer.

### Desired state
- When a snapshot is clicked (fullscreen viewer opens), show the same zoom in / zoom out / expand (fullscreen) buttons that exist on the main chart preview surface.
- Mouse wheel over the snapshot zooms in/out (wheel up = zoom in, wheel down = zoom out), clamped to the same min/max (1.0–3.0) with the same 0.25 step.
- Reset zoom when a new snapshot is loaded.

### Files to touch
- `MainWindow.xaml` — `ImageViewerLayer`: add Zoom Out / Zoom In / Expand buttons to the top toolbar; add `PreviewMouseWheel` or `MouseWheel` handler on `FullScreenImage`
- `MainWindow.xaml.cs` — add zoom button click handlers and a mouse-wheel zoom handler for the fullscreen viewer; share `SetChartZoom`/`UpdateZoomButtons` logic with the main preview

---

## Change 4: Menu layout — width 1/3 of current; slide left to open new section

### Current state
- `MenuDrawerMaxWidth = 760`, `MenuDrawerMinWidth = 320` (MainWindow.xaml.cs line ~61)
- `GetMenuDrawerWidth()` clamps `min(760, window width - 32)` (line ~344)
- `MenuExpandFrame` Width="760" in XAML (line ~1869)
- Menu root page has two entries (Settings, About). Clicking swaps panel visibility inside the same drawer (`ShowMenuPage`), no slide animation between sections.
- Drawer slides in/out from right via `SetMainMenuOpen` (lines ~1014-1083).

### Desired state
- Drawer width reduced to roughly 1/3 of current: max ~250-260 px (instead of 760). Min width adjusts accordingly (~110-120).
- When a menu item (Settings, About) is clicked, the drawer content slides left to reveal that section (a slide transition between root page and child pages), rather than an instant visibility swap.

### Files to touch
- `MainWindow.xaml.cs` — `MenuDrawerMaxWidth`, `MenuDrawerMinWidth`, `GetMenuDrawerWidth()` constants
- `MainWindow.xaml` — `MenuExpandFrame` width
- `MainWindow.xaml.cs` — `ShowMenuPage()`: add a slide-left animation when transitioning root → settings/about, and slide-right on back

---

## Change 5: Newsfeed — mouse drag to scroll; always-visible scrollbar

### Current state
- Newsfeed has three sections: Economic calendar, News feed, Heavyweights (lines ~1169-1403 in XAML)
- Scrollbars use `OverlayScrollBarStyle` (App.xaml lines ~218-257): width 10px, transparent track, thumb floats on top — currently auto-hides based on `ComputedVerticalScrollBarVisibility`
- No mouse-drag scrolling on any of the three lists.

### Desired state
- Mouse drag (left-button down + move) scrolls all three lists: Economic calendar, News feed, Heavyweights.
- Scrollbar stays visible when content is scrollable (do not auto-hide); keep a dedicated scrollbar track/thumb area always present.

### Files to touch
- `MainWindow.xaml` — CalendarList, NewsList, IndexConstituentsList: add `PreviewMouseLeftButtonDown`/`PreviewMouseMove`/`PreviewMouseLeftButtonUp` drag handlers OR attach behaviors
- `MainWindow.xaml.cs` — implement drag-scroll logic (capture mouse, track delta, adjust ScrollViewer.VerticalOffset)
- `App.xaml` — `OverlayScrollBarStyle`: set `Visibility` to `Visible` (or use a non-auto value) so the scrollbar track is always present when scrollable
- `MainWindow.xaml` — `OverlayScrollViewer` template: ensure scrollbar column is always allocated

---

## Change 6: Newsfeed mini-chart — 1-day latest, daily on click, multi-source fallback

### Current state
- Heavyweight rows use `Sparkline` control (Controls/Sparkline.cs) showing trend closes from `_trendCache` (ConstituentTrendCache)
- `HeavyweightRow_Loaded` (lines ~2709-2749) fetches closes lazily per row via `_trendCache.GetClosesAsync`
- `ShowStockChartAsync` (lines ~2345-2432) loads 180-day daily history from Tencent (`_quoteService.GetDailyHistoryAsync`) — single source only
- StockQuoteService (Services/StockQuoteService.cs) fetches from Tencent's `qt.gtimg.cn` and `web.ifzq.gtimg.cn` — only one provider family

### Desired state
- Mini-chart (sparkline) shows only the latest one day of data (single close or a tiny 1-day sparkline)
- When the mini-chart / stock code is clicked, acquire a full daily timeframe chart
- When data acquisition fails (mini chart or full chart), try multiple different publicly available sources (fallback chain) before reporting failure

### Files to touch
- `Controls/Sparkline.cs` — optionally adjust to render a single-day or minimal sparkline
- `Models/IndexConstituent.cs` — may need a field for latest close / one-day data
- `Services/StockQuoteService.cs` — add fallback sources (e.g., Yahoo Finance, Stooq, Alpha Vantage free endpoint, etc.) for both quote-change and daily-history endpoints
- `MainWindow.xaml.cs` — `ShowStockChartAsync`: try Tencent first, then fall back to other sources on failure
- `Services/ConstituentTrendCache.cs` — mini-chart data source selection

---

## Change 7: About page — match example about section

### Current state
- `AboutExpandPanel` in MainWindow.xaml (lines ~2098-2143): three cards — title/version, "What it does", "Disclaimer"
- `AppInfo.DisplayVersion` returns `v{major}.{minor}` from assembly version
- Image 3 shows example: "Local AI Server v0.3", developer name, location, role, and a description paragraph.

### Desired state
- Redesign the About page to match the example layout: app name + version prominently, developer info (name, role, location), and a descriptive paragraph about what the app does.
- Keep the dark-navy card styling consistent with the rest of the app.

### Files to touch
- `MainWindow.xaml` — `AboutExpandPanel`: restructure content to match the example (title, version, developer line, description)
- `AppInfo.cs` — may need additional metadata fields (developer name, location) if they should be configurable

---

## Change 8: Settings files — only ChartAnalysis.json in app runtime directory

### Current state
- `ProviderSettingsFile.FilePath` (line ~44): uses `AppContext.BaseDirectory` (next to .exe), falls back to parent if in a "bundle" folder
- `ProviderSettingsFile.WritablePath` (line ~64): if not writable next to .exe, falls back to `AppDataPath` = `%AppData%\ChartAnalysis\ChartAnalysis.json`
- `NewsfeedSettingsService.Load()` — comment in NewsfeedSettings.cs says `%AppData%\Newsfeed\settings.json`
- `AtomicJsonFile.WriteAllText` writes to the resolved path

### Desired state
- All settings files are named `ChartAnalysis.json`
- Settings files are written ONLY in the app's runtime directory (next to the .exe / `AppContext.BaseDirectory`)
- No files created in `%AppData%`, `%LocalAppData%`, or any other directory outside the app's runtime directory
- Remove Newsfeed settings file path (`%AppData%\Newsfeed\settings.json`) — consolidate into ChartAnalysis.json or keep newsfeed settings in memory/runtime dir only

### Files to touch
- `Services/ProviderSettingsFile.cs` — remove AppData fallback; always use runtime directory; remove legacy ini migration or keep it local only
- `Services/NewsfeedSettingsService.cs` — change storage path to runtime directory, filename `ChartAnalysis.json` (or merge into the provider settings document)
- `AppSettings.cs` — verify it also uses runtime directory only
- Any other service that writes settings outside the app folder

---

## Implementation Order (suggested)

1. Change 8 (settings file path) — foundational, affects all persistence
2. Change 1 (equal card widths) — simple XAML + code-behind
3. Change 4 (menu width + slide) — UI layout + animation
4. Change 2 (price ladder fields) — model + XAML template
5. Change 3 (snapshot buttons + wheel zoom) — viewer XAML + handlers
6. Change 5 (drag scroll + always-visible scrollbar) — list behaviors + scrollbar style
7. Change 6 (mini-chart data + multi-source) — service fallback chain
8. Change 7 (About page redesign) — XAML only

---

## Testing notes

- After each change, run the app and verify: window opens, cards align, menu opens/closes, settings save/load to `ChartAnalysis.json` next to the .exe, newsfeed lists scroll with drag and show scrollbar, stock chart fetches with fallback, About page matches example.
- Verify no new files appear outside the app runtime directory after changing settings.