# Plan: Rebuild Analysis/Newsfeed layout, structured AI sections, drawer, and sliding stock chart

## Context
WPF on .NET 10 (`net10.0-windows`); entry point is `MainWindow.xaml(.cs)`, shared styles are in `App.xaml`, and the AI pipeline is `Services/AiAnalysisService.cs`. Build with `dotnet build ChartAnalysis.slnx -c Debug`; after Slice 1, gate slices with `dotnet test ChartAnalysis.slnx -c Debug`. Preserve the existing button-state restyle, capture pipeline, in-RAM history, providers, tray, and auto-mode behavior.

Match the screenshots' structure and visual hierarchy: dark-navy surfaces, blue action accent, green/red sentiment, large captured chart + verdict, three lower analysis cards, and three Newsfeed columns. Keep responsive fallbacks rather than forcing a fixed desktop canvas. New AI JSON fields are additive with legacy fallbacks; never invent probabilities, trend data, headlines, or metadata.

The menu is a click-driven full-height right drawer capped at 760 px, with Settings and About pages. The stock chart covers Calendar + News in the wide Newsfeed while Heavyweights stays visible on the right. Set assembly version 0.1.0 and display `v0.1`.

## [ ] Slice 1: Make the test suite orchestrator-runnable
- Owner: backend
- Files: `.gitignore (edit)`, `ChartAnalysis.slnx (edit)`, `AssemblyInfo.cs (edit)`, `ChartAnalysis.Tests/ChartAnalysis.Tests.csproj (edit)`, `ChartAnalysis.Tests/ContractSmokeTests.cs (create)`
- Requirements:
  - Remove only `/ChartAnalysis.Tests/` from `.gitignore`; keep `bin/`, `obj/`, and the main project's `ChartAnalysis.Tests\**` compile exclusions.
  - Add `ChartAnalysis.Tests\ChartAnalysis.Tests.csproj` to `ChartAnalysis.slnx`.
  - Target `net10.0-windows`, keep `OutputType=Exe`, implicit usings, nullable, and `Program.cs`; add `UseWPF=true`, `IsTestProject=true`, and `IsPackable=false`.
  - Replace all linked source `Compile` entries with one `ProjectReference` to `..\ChartAnalysis.csproj`; add `Microsoft.NET.Test.Sdk` 17.12.0 and `MSTest.TestAdapter`/`MSTest.TestFramework` 3.6.4. Update the stale dependency-free comment.
  - Add `[assembly: InternalsVisibleTo("ChartAnalysis.Tests")]` with the required using in `AssemblyInfo.cs`.
  - Add one MSTest `ContractSmokeTests` class with a passing test that a new `AnalysisResult` has an empty `Predictions` list.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds and executes `ContractSmokeTests`; the existing `Program.cs` still compiles.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 2: Add the structured analysis schema
- Owner: builder
- Files: `Models/AnalysisResult.cs (edit)`, `Models/PriceLadderLevel.cs (create)`, `Models/NewsHighlight.cs (create)`, `ChartAnalysis.Tests/AnalysisSchemaTests.cs (create)`
- Requirements:
  - Add nullable decimal `BullProbability` and `BearProbability`, `List<PriceLadderLevel> PriceLadder` initialized empty, and nullable `NewsHighlight? NewsHighlight` to `AnalysisResult`; retain every existing property.
  - `PriceLadderLevel` has nullable decimal `Price`, string `Label`, string `Side`, nullable decimal `Probability`, and string `Reason`; strings default to empty. `Side` values used by the app are `resistance` and `support`.
  - `NewsHighlight` has string `Headline`, `Source`, `Age`, and `Summary`, all defaulting to empty.
  - Do not serialize `RawJson` differently and do not rename legacy fields.
  - Tests cover defaults and round-trip all new properties through `System.Text.Json` without losing legacy properties.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `AnalysisSchemaTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 3: Request every redesigned AI section explicitly
- Owner: backend
- Files: `Services/AiAnalysisService.cs (edit)`, `ChartAnalysis.Tests/AiPromptContractTests.cs (create)`
- Requirements:
  - Extend `BuildJsonInstruction`; make it `internal static` for direct contract tests. Keep `BuildSystemPrompt`, `BuildUserPrompt`, endpoint construction, request payload, `response_format: json_object`, and raw request/response capture unchanged.
  - Document existing mappings in the JSON instruction: `rationale` = AI Executive Insight, `recommendation` = Recommendation, `evidence` = bullets, `indicators` = chips, `currentPrice` = PRICE NOW, and existing reversal/horizon/timeframe fields = verdict badges.
  - Require numeric `bullProbability` and `bearProbability` in the 0–100 range, summing to 100.
  - Require `priceLadder` as an array of objects with numeric `price`, string `label`, `side` (`resistance` or `support`), numeric nullable `probability`, and string `reason`. Ask for the two nearest meaningful levels above and below current price; do not ask the AI to duplicate current price as a ladder row.
  - Require nullable object `newsHighlight` with `headline`, `source`, `age`, and `summary`. Instruct the model to copy headline/source/age only from supplied news context, use null when no relevant supplied item exists, and never invent citations.
  - Tests assert the instruction contains every new field name, the 100% rule, ladder side values, and the no-invented-news rule.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `AiPromptContractTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 4: Parse the new AI fields with legacy-safe fallbacks
- Owner: builder
- Files: `Services/AiAnalysisService.cs (edit)`, `ChartAnalysis.Tests/AiAnalysisServiceParsingTests.cs (create)`
- Requirements:
  - Make `ParseResult` and `ParsePrice` `internal static`; keep their existing call sites and legacy aliases unchanged.
  - In the strict JSON initializer, parse `bullProbability`/`bearProbability` through existing `ParsePercent`, structured `priceLadder`, and nullable `newsHighlight`. Accept numeric or string numeric values, just as existing percentages/prices do.
  - Ladder parsing accepts `label`/`name`, `side`/`kind`/`type`, `probability`/`percent`/`chance`, and `reason`/`rationale`; trim strings, lowercase `side`, and discard entries without a valid price.
  - News parsing returns null for a missing/null/non-object value or when all four fields are blank. Missing new fields leave null/empty defaults and must not affect old responses.
  - Keep code-fence, sanitizing, and `ParseLenient` behavior. Lenient parsing may leave nested new fields empty, but must still parse legacy fields without throwing.
  - Preserve the existing fraction-probability convention used by `GetDisplayablePredictionScenarios`: when providers return probabilities as 0–1 fractions, normalize them to percentages before display.
  - Tests cover a full new response, old-field-only response, string numerics, fractional probabilities, invalid ladder rows, blank news, and malformed/lenient JSON.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `AiAnalysisServiceParsingTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 5: Build normalized dashboard presentation data
- Owner: builder
- Files: `Models/PriceLadderDisplayItem.cs (create)`, `Services/AnalysisDashboardFactory.cs (create)`, `ChartAnalysis.Tests/AnalysisDashboardFactoryTests.cs (create)`
- Requirements:
  - Add public static `AnalysisDashboardFactory.GetBullBearSplit(AnalysisResult)` returning `(decimal Bull, decimal Bear)?`, and `BuildPriceLadder(AnalysisResult)` returning `IReadOnlyList<PriceLadderDisplayItem>`.
  - Probabilities are clamped to 0–100 and normalized to total 100. One supplied side implies the other. If both are absent, sum legacy prediction probabilities whose labels contain `bull` or `bear` and normalize those; return null when there is no usable evidence, never 50/50 by default.
  - Preserve legacy fraction handling before normalization; replace the overlapping probability grouping in `BuildPredictionSideDisplayItems` with this shared implementation once the new card consumes it.
  - `PriceLadderDisplayItem` exposes decimal `Price`, string `PriceText`, `LabelText`, `ProbabilityText`, `Side`, and bool `IsCurrent`. Format prices with invariant `N2`; current row has `Side=current`, `IsCurrent=true`, label `PRICE NOW`, and blank probability.
  - Prefer structured ladder entries. Otherwise flatten legacy prediction targets and parse their prices with `AiAnalysisService.ParsePrice`; if none are parseable, parse legacy support/resistance strings. Determine missing side by comparison with current price, deduplicate identical price+side rows, and discard rows equal to current price.
  - With current price, select the nearest two rows above and below, insert one current row, and sort descending. Without current price, take at most five rows sorted descending.
  - Tests cover normalization, one-sided/missing probabilities, legacy prediction fallback, support/resistance fallback, deduplication, current-row insertion, ordering, and empty data.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `AnalysisDashboardFactoryTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 6: Apply the screenshot visual system without regressing button states
- Owner: frontend
- Files: `App.xaml (edit)`, `MainWindow.xaml (edit)`
- Requirements:
  - Remap shared brushes to the screenshots' dark-navy system: app `#0B1118`, cards `#111A24`, card borders `#233142`, primary text `#F3F6FB`, secondary text `#93A1B3`, bullish `#35C78A`, bearish `#F26D7D`, blue accent `#4F86E8`.
  - Restyle button brushes to navy equivalents while retaining the recent enabled/disabled contrast, slim dimensions, no post-click focus highlight, and `ToggleButtonState.IsActive` trigger. Active toggles use the blue accent with white content.
  - Add keyed `AccentButton` based on the implicit Button style: blue fill, white text, lighter blue hover, darker blue pressed, and the same clearly muted disabled state as other buttons.
  - Cards use 10 px corners, 1 px borders, 14–16 px padding, and 12 px inter-card spacing. Keep all existing resource keys used elsewhere valid.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds and all XAML resources resolve at build time.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 7: Reformat the Analysis header and primary actions
- Owner: frontend
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Replace the two top cards with one borderless header: left title `Analysis`, green status dot, and subtitle containing the existing `StatusText`, `NextRunText`, and `AnalysisTimeoutText`; right actions in order Capture & Analyze, Auto, Newsfeed, hamburger.
  - Move the existing newsfeed status text/panels into that same subtitle area and keep `UpdateMainStatusBarVisibility` switching between Analysis and Newsfeed status content.
  - Keep all existing button names and Click handlers. `AnalyzeNowButton` becomes a text `AccentButton` reading `Capture & Analyze`; `NewsfeedButton` becomes a text button; `MainMenuButton` remains `☰`.
  - Auto mode reads `Auto: Off` or `Auto: On`, with a green dot only while on. Update `StartAutoUi`, `StopAuto`, and `SetBusy` so text, enabled state, active toggle state, and tooltips stay synchronized; pressing it during auto mode still stops auto mode.
  - Do not change capture cancellation, queued captures, countdown logic, or auto-refresh timers.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds; named controls used by code-behind all still exist.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 8: Rebuild the captured-chart card and history controls
- Owner: frontend
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Set the top Analysis row to a 3:2 captured-chart/verdict split on wide windows; retain the existing stacked narrow-window behavior.
  - Captured header reads `CAPTURED CHART` plus the result's visible timeframes joined with ` / `. Put previous arrow, `HistoryPositionText` (`1 of 1`), next arrow, and a text `Save` button in its header using the existing history/save handlers.
  - Move `ShowRawExchangeButton` and `CopyAnalysisButton` to the verdict header without removing their functionality. `SaveReportButton` still exports the entry at the current history position.
  - Increase the chart preview to a 360 px high clipped surface with a small `Captured: <source> · <relative time>` badge sourced from the selected history entry; retain the empty placeholder.
  - Add zoom-in, zoom-out, and fullscreen overlay buttons. Zoom uses a centered `ScaleTransform`, range 1.0–3.0 in 0.25 steps, disables buttons at limits, and resets to 1.0 whenever another capture/history entry is shown. Fullscreen uses the existing image viewer path.
  - Update `UpdateHistoryNavButtons`, `ShowHistoryEntryAtPosition`, `DisplayResult`, and new-result rendering for title, position, badge, and zoom reset.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds; history navigation, save, raw viewer, and copy handlers remain wired.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 9: Rebuild the AI Verdict card
- Owner: frontend
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Layout, top to bottom: `AI VERDICT` + confidence badge; large color-coded `TrendText`; bull/bear percentage labels and one two-segment horizontal bar; reversal/reversal-TF/horizon badges; `AI Executive Insight`; `Recommendation`; small risk note.
  - Executive Insight binds to `Rationale` with the existing `Summary` fallback; Recommendation uses `Recommendation`; empty fields show neutral placeholders rather than collapsing the whole card.
  - Use `AnalysisDashboardFactory.GetBullBearSplit`. Set bull/bear labels and star-sized bar columns from the result, bull green and bear red; when null show `-` and equal neutral-grey segments, not invented percentages.
  - Preserve possible-signal/signal-bias/data-quality information in the badge wrap panel, and preserve existing trend/reversal normalization and entry-alert logic.
  - Keep the raw/copy buttons compact in the card header and ensure history navigation rerenders every new element.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds, including dashboard factory tests used by this card.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 10: Add Price Ladder, Evidence/Indicators, and News Context cards
- Owner: frontend
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Replace the old Analysis details/prediction layout with three responsive cards: `PRICE LADDER & SCENARIOS`, `EVIDENCE & INDICATORS`, and `NEWS CONTEXT`. Wide widths use three columns; narrow widths stack without horizontal overflow.
  - Price ladder binds to `AnalysisDashboardFactory.BuildPriceLadder`: descending rows, blue/neutral resistance, red-tinted support, highlighted cyan current row, right-aligned probabilities, and a chevron only on the current row.
  - Evidence binds to the existing `Evidence` strings as bullets; indicators binds to existing `Indicators` as chips. Empty lists show one neutral `None returned.` row.
  - News Context uses `NewsHighlight.Headline` in bold, its `Summary` as body, and `Source · Age` as metadata. If structured summary is blank, use legacy `NewsContext` as the body. If no structured headline exists, show legacy `NewsContext` alone with no fabricated source/age; if both are empty show `No news context returned.`
  - Add `View Full Newsfeed`; its handler calls `SetNewsfeedOpen(true)` and leaves the selected analysis/history intact.
  - Update `BuildAnalysisReportText` to include bull/bear split, price ladder rows, and structured news while preserving all legacy report sections and raw JSON export.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds; the Analysis screen has all three new cards and the report builder still compiles against history entries.
- Verify: reviewer + preflight + docs
- Pause for user: yes

## [ ] Slice 11: Add real heavyweight sparkline data and rendering
- Owner: builder
- Files: `Models/IndexConstituent.cs (edit)`, `Controls/Sparkline.cs (create)`, `ChartAnalysis.Tests/IndexConstituentTrendTests.cs (create)`
- Requirements:
  - Add `IReadOnlyList<double> TrendCloses` defaulting to empty and bool `HasTrend` to `IndexConstituent`; setting values raises `PropertyChanged` for both. `CopyFrom` copies the values so `Clone`, quote sync, and history snapshots preserve them.
  - Add a WPF `Sparkline` FrameworkElement with dependency properties `IReadOnlyList<double> Values` and `Brush Stroke`; property changes invalidate rendering.
  - Render a 2 px inset polyline normalized independently in X/Y from the supplied closing prices. Filter non-finite values; fewer than two valid points renders blank. Do not generate synthetic points or axes.
  - Tests verify change notifications, copy/clone independence and preservation, and empty/non-finite input handling for any pure normalization helper exposed internally by the control.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `IndexConstituentTrendTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 12: Add a throttled single-flight trend cache
- Owner: builder
- Files: `Services/ConstituentTrendCache.cs (create)`, `ChartAnalysis.Tests/ConstituentTrendCacheTests.cs (create)`
- Requirements:
  - Constructor accepts `Func<string, CancellationToken, Task<IReadOnlyList<DailyPrice>>> historyLoader` and an optional `Func<DateTimeOffset>` clock, allowing `StockQuoteService.GetDailyHistoryAsync` in production and an in-memory fake/controlled clock in tests.
  - `GetClosesAsync(string quoteSymbol, CancellationToken cancellationToken)` returns up to 30 ascending closing prices, using the existing history loader with `tradingDays=30`.
  - Limit all history fetches to four concurrent requests and coalesce concurrent requests for the same symbol. Cache only successful results containing at least two finite closes for 10 minutes; never cache failures/empty results.
  - Caller cancellation abandons that caller without cancelling the shared fetch. `CancelAll()` cancels in-flight work for real window shutdown and prevents stale completions from being cached.
  - Tests prove single-flight behavior, four-request concurrency limit, ten-minute cache hits through the injected clock, empty/failure retry, and caller cancellation semantics.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `ConstituentTrendCacheTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 13: Lazily populate visible heavyweight trends
- Owner: backend
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Create one `ConstituentTrendCache` backed by `_quoteService.GetDailyHistoryAsync` and retain it for the window lifetime; call `CancelAll()` on the real close path.
  - Add `Loaded="HeavyweightRow_Loaded"` to the heavyweight row root. For a row with a nonempty `QuoteSymbol` and no fresh cached trend, await `GetClosesAsync`; assign the result to that row's `TrendCloses` only if its current `QuoteSymbol` still matches and the window is not closed.
  - Do not reload an already populated row on every layout pass, do not block quote refreshes/UI, and leave the sparkline blank on empty/failed responses without showing modal errors.
  - Catch expected cancellation and per-row request failures; no unobserved async-void exceptions. Index changes and row recycling must not apply one symbol's trend to another symbol.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds and all heavyweight row event references resolve.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 14: Reformat the Newsfeed into the three screenshot columns
- Owner: frontend
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Header has Newsfeed title/subtitle on the left and updated-local-time text, `Important only`, and `Refresh` on the right; retain the existing refresh/filter handlers and status updates.
  - Wide layout uses three equal bordered cards with 12 px gutters: Economic calendar, News feed, `<Index> heavyweights`. Update `UpdateNewsfeedLayout` thresholds/definitions while preserving its no-reparenting guarantee and narrow fallbacks.
  - Calendar header shows event count and `Yesterday through Sunday`; preserve the coming-up banner and use columns Time, Event, Actual, Fcst, Prior. News header shows headline count and `Market headlines · last 24 hours`; each story shows title, source, and age without invented category tags.
  - Heavyweights header shows constituent count and `heaviest first`; retain the real change-distribution bar. Rows are `#`, Stock (name over `code · weight`), Trend, and right-aligned `Chg %`.
  - Trend cell contains an 84×26 `Sparkline` inside a transparent Button whose DataContext is the row's `IndexConstituent`; stroke follows `ChangeLevel` using the existing up/down brushes. Wire both this Button and the stock-code Button to `StockCodeButton_Click`; no dummy trend shapes.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds; all existing Newsfeed refresh, layout, distribution, and row bindings still compile.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 15: Set application version 0.1.0
- Owner: backend
- Files: `ChartAnalysis.csproj (edit)`, `AppInfo.cs (create)`, `ChartAnalysis.Tests/AppInfoTests.cs (create)`
- Requirements:
  - Set `<Version>0.1.0</Version>` in the main project, producing assembly/file version 0.1.0.0 without changing publish targets.
  - Add static `AppInfo.DisplayVersion` that reads the executing assembly version and formats `v<major>.<minor>`; fall back to `v0.1` only if assembly metadata is unavailable.
  - Test that `DisplayVersion` equals `v0.1`.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `AppInfoTests`.
- Verify: reviewer + preflight
- Pause for user: no

## [ ] Slice 16: Replace hover menu with full right Settings/About drawer
- Owner: builder
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Replace `MainMenuContainer` hover/width expansion with a full-height, right-anchored drawer using `MenuExpandFrame`, a `TranslateTransform`, and the existing backdrop. Width is `min(760, window width - 32)` with a minimum usable width of 320; animate X to 0 on open and to drawer width on close, 220 ms ease-out/180 ms ease-in.
  - Drawer root contains two `MenuEntryButton` entries: Settings and About. Clicking either swaps to that page inside the same fully opened drawer; no hover pinning or partial expansion remains. Each page has a Back button returning to the root.
  - Move the existing `AiSettingsExpandPanel` content unchanged into the Settings page so every named input/handler remains functional. Add `AboutExpandPanel` with `Chart Analysis AI`, `AboutVersionText` set from `AppInfo.DisplayVersion`, the screenshot→AI→verdict description, and the existing not-financial-advice disclaimer.
  - Hamburger and backdrop toggle/close as today; Escape closes the drawer. Track intended X offsets so rapid toggles do not jump, collapse only after close completes, and keep the drawer above Analysis/Newsfeed.
  - Remove the menu-close path's unconditional `HideStockChart`; the stock chart closes only through its own close path or when Newsfeed closes.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds; Settings controls, About version, drawer handlers, and Escape references all resolve.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 17: Auto-hide every scrollbar except during actual scrolling
- Owner: builder
- Files: `Controls/AutoHideScrollBehavior.cs (create)`, `App.xaml.cs (edit)`, `ChartAnalysis.Tests/AutoHideScrollBehaviorTests.cs (create)`
- Requirements:
  - Register `ScrollViewer` class handlers for Loaded, Unloaded, and ScrollChanged once in `App.OnStartup` before creating `MainWindow`, covering main scrollers, Newsfeed list inners, Settings, combo popups, and PromptResponseWindow text viewers.
  - At idle, change vertical Auto/Visible to Hidden and horizontal Auto/Visible to Hidden; preserve Disabled. Use per-viewer state containing original visibility values and a DispatcherTimer, with no static strong references to unloaded viewers.
  - Show relevant bars only when `ScrollChangedEventArgs.VerticalChange` or `HorizontalChange` is nonzero, then hide after 700 ms without offset changes. Content-size-only changes and wheel attempts at a scroll boundary do not reveal bars.
  - While a thumb/drag has mouse capture, postpone hiding and restart the timeout; keyboard and drag scrolling also reveal bars. Unloading stops the timer.
  - Keep overlay scrollbars overlaying content and do not alter scroll offsets. Expose an internal pure offset-change predicate for tests.
  - Tests run WPF checks on an STA thread and verify Hide/Show restores the intended states, Disabled is preserved, and the offset predicate rejects zero/layout-only changes.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` passes, including `AutoHideScrollBehaviorTests`.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 18: Slide the large stock chart across Calendar + News
- Owner: builder
- Files: `MainWindow.xaml (edit)`, `MainWindow.xaml.cs (edit)`
- Requirements:
  - Move `StockChartExpandFrame` out of `ResultsHostGrid` into `NewsfeedColumnsGrid`, above Calendar + News with `Grid.Column=0`, `Grid.ColumnSpan=3`, `Panel.ZIndex=10`, and a `TranslateTransform`. Heavyweights in column 4 remains visible and interactive in the wide layout.
  - `StockCodeButton_Click` no longer calls `SetNewsfeedOpen(false)`; it opens Newsfeed if necessary and awaits `ShowStockChartAsync(stock)`. Both code and mini-chart buttons therefore use the same selection path.
  - Replace opacity-only `ShowStockChartFrame`/`HideStockChart` with X translation: enter from `ActualWidth` to 0 over 250 ms ease-out; close from 0 to `ActualWidth` over 200 ms ease-in, then collapse/clear. Track intended position/state so rapid open/close does not jump or reopen.
  - If the frame is already visible, selecting another row updates title, stats, and history without replaying the slide. Preserve `_stockHistoryCts` cancellation and `_stockHistoryCode` checks so only the latest selection can render.
  - Keep the top-right X button. Escape priority is fullscreen image viewer first, then the open stock chart, then the right drawer, then Newsfeed.
  - Closing Newsfeed closes the chart immediately; opening/closing Settings does not close it.
  - In the wide layout the overlay covers exactly Calendar + News. In narrow stacked fallback layouts it may cover the Newsfeed content region for usability, but its X button must remain visible and no row/container is reparented.
- Acceptance: `dotnet test ChartAnalysis.slnx -c Debug` succeeds; the chart frame is a child of `NewsfeedColumnsGrid`, Heavyweights is outside its wide-layout span, and all async/Escape/close call sites compile.
- Verify: reviewer + preflight + docs
- Pause for user: no

## [ ] Slice 19: Final regression gate and usage documentation
- Owner: frontend
- Files: `README.md (edit)`
- Requirements:
  - Update Usage and What the AI returns for the new Analysis header, captured-chart/history controls, verdict probability bar, price ladder, evidence/indicators, and structured News Context.
  - Document the three-column Newsfeed and real lazy-loaded mini trends, clicking code/trend to slide the large chart over Calendar + News, X/Escape close, and selecting another stock while open.
  - Document the full right Settings/About drawer, `v0.1`, and scrollbars that appear only during scrolling.
  - Update test instructions to `dotnet test ChartAnalysis.slnx -c Debug`; retain the existing optional `dotnet run --project ChartAnalysis.Tests` runner note.
  - Review the final diff for stale element references, removed legacy functionality, placeholder/fabricated data, async races, and accidental changes to the earlier button accessibility fixes.
- Acceptance: `dotnet build ChartAnalysis.slnx -c Debug` and `dotnet test ChartAnalysis.slnx -c Debug` both succeed; README matches the implemented controls and commands.
- Verify: reviewer + preflight + docs
- Pause for user: yes
