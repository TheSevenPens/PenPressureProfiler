# UI Map

A labeled layout of every named control in `MainWindow.axaml` and `StabilityEditWindow.axaml`.
Each `x:Name` is the handle you'd reach for when changing or referencing UI from code.

For interaction behaviors (keyboard shortcuts, chart nav) see [USERMANUAL.md](USERMANUAL.md).
For wiring see [CONTROL_FLOW.md](CONTROL_FLOW.md).

---

## MainWindow

```
┌───────────────────────────────────────────────────────────────────────────────────┐
│ MENU (DockPanel.Dock=Top):  Edit → Metadata… │ Tools → Measure Scale Lag… / Options… │ Chart │ Help │
├───────────────────────────────────────────────────────────────────────────────────┤
│ RIBBON (DockPanel.Dock=Top — StackPanel of controls:RibbonGroup, left→right)        │
│ ┌─────────┬─────┬──────────────┬────────────────┬──────┬───────────────┬──────────┐ │
│ │ DEVICES │ PEN │ PEN PRESSURE │ SCALE PRESSURE │ MODE │ AUTO-CAPTURE │ ACCUM. SETTINGS │ │
│ │ Tablet  │ …   │ raw/smooth/  │ phys pressure  │ view │ (Curve +       │ ACCUMU-  │ │
│ │ Scale   │     │ rate/norm +  │ scale rate     │ mode │  Time series)  │ LATOR    │ │
│ │ Logging │     │ pressureBar  │                │ +    │ Start/Edit…/   │ (Accum   │ │
│ │         │     │              │                │ follow│ summary       │ only)    │ │
│ └─────────┴─────┴──────────────┴────────────────┴──────┴───────────────┴──────────┘ │
├──────────────────────────────────────────────────┬────────────────────────────────┤
│ CENTRE (Grid.Column 0, *)                         │ RIGHT (Grid.Column 1, 580px)   │
│ Grid (overlapping AvaPlots + overlay)             │ Grid (overlapping DockPanels)  │
│                                                   │                                │
│ ┌─ stabilityPlotView (AvaPlot, Curve scatter) ─┐  │ panel_right_stability (Curve)  │
│ │ accumPlotView     (AvaPlot, Accumulator)     │  │ ┌─ CaptureListSection ──────┐  │
│ │ monitorView (Grid, Time series mode):        │  │ │ Actions:                  │  │
│ │   monitorPenPlot   (AvaPlot, row 0)          │  │ │  [Record][↑↓ sort][Edit…] │  │
│ │   monitorScalePlot (AvaPlot, row 1)          │  │ │  [Clear All][Save…][Load…]│  │
│ │ PenInputSurface (Border, transparent overlay,│  │ │ Meta: reading_stability_  │  │
│ │   always on top, AvaloniaPointerSession)     │  │ │       unique              │  │
│ └──────────────────────────────────────────────┘  │ │ Body: listBox_stability_  │  │
│  (chart visibility driven by ribbon MODE          │ │       captures            │  │
│   via SetActiveTab())                              │ └───────────────────────────┘  │
│                                                   │                                │
│                                                   │ panel_right_accumulator (Accum)│
│                                                   │ ┌ reading_accum_samples +   ┐  │
│                                                   │ │ txt_accum_status          │  │
│                                                   │ │ ┌─ CaptureListSection ──┐ │  │
│                                                   │ │ │ "BUCKETS"             │ │  │
│                                                   │ │ │ Body: listBox_accum_  │ │  │
│                                                   │ │ │       table           │ │  │
│                                                   │ │ └───────────────────────┘ │  │
│                                                   │ │ right of it: "READINGS"   │  │
│                                                   │ │  cards (listBox_), then  │  │
│                                                   │ │  seg_range_overview tabs  │  │
│                                                   │ │  chart_range_overview     │  │
│                                                   │ └───────────────────────────┘  │
└──────────────────────────────────────────────────┴────────────────────────────────┘
```

There is **no left panel** anymore. All live readouts and connection/logging
controls live in the **ribbon** (a `StackPanel` of `controls:RibbonGroup`), and the
former HELP ribbon group has been folded into the top **Menu** bar. The window has
two working areas: the **centre charts** and the **right captures pane**, both driven
by the ribbon **MODE** dropdown. The right pane is flat (no card, no "CAPTURES"
heading wrapper) — it holds two overlapping `DockPanel`s, one per mode, each a single
`CaptureListSection`.

### Menu bar

| Menu | Item | Handler | Role |
|---|---|---|---|
| **Edit** | **Metadata…** | `btn_edit_metadata_Click` | Opens [`MetadataEditWindow`](#metadataeditwindow); on Done, replaces `MainWindow._metadata` |
| **Tools** | **Measure Scale Lag…** | `btn_measure_scale_lag_Click` | Opens `MeasureScaleLagWindow` to measure the pen→scale response lag (τ). |
| **Tools** | **Options…** | `btn_options_Click` | Opens the modal [`OptionsWindow`](#optionswindow); on Done, applies the returned `AppOptions` (currently the Accumulator scale-lag toggle). |
| **Chart** | **Save Image as PNG…** | `btn_chart_save_png_Click` | Saves the active chart (`ActiveChartVisual()`) as a PNG via a save dialog. |
| **Chart** | **Copy Image to Clipboard** | `btn_chart_copy_image_Click` | Copies the active chart image to the clipboard (CF_DIB + PNG). See [`ChartImage`](../PenPressureProfiler/Controls/ChartImage.cs). |
| **Help** | **About** | `btn_about_Click` | Opens the modal `AboutWindow` (version + GitHub repo / README links). Moved here from the old HELP ribbon group. |

### Ribbon → role

| `x:Name` | Type | Role |
|---|---|---|
| `row_tablet` | StatusDotRow | DEVICES → Tablet row; status dot + label, holds `ApiCombo` |
| `ApiCombo` | ComboBox | Selects `InputApi` backend (WinTab / WM_POINTER (Avalonia)); change starts a new session |
| `row_scale` | StatusDotRow | DEVICES → Scale row; tri-state dot (red = no port / error, yellow = idle, green = reading) |
| `comboBox_comport` | ComboBox | Available `SerialPort.GetPortNames()` (Scale row) |
| `btn_scale_record` | Button | Toggle scale read (Scale row); label "Start" / "Stop" |
| *(tested-scale note)* | TextBlock | Under the Scale row: "Tested with the U.S. Solid USS-DBS86-5 balance (9600 baud)…" — reads weights only; the scale accepts no serial commands, so tare/zero is done on the scale itself. |
| `row_logging` | StatusDotRow | DEVICES → Logging row; dot green when CSV logging active |
| `btn_log_toggle` | Button | Toggle CSV logging (Logging row); label "Start Logging" / "Stop Logging" |
| *(folder button, no x:Name)* | Button (📁) | `btn_open_log_folder_Click` — opens `Documents\PenPressureProfiler\Logs\` (Logging row) |
| `ProximityDot` / `ProximityLabel` | Ellipse + TextBlock | PEN group — **in-range** indicator: "Proximity" (orange) / "Out" (gray). Independent of tip state |
| `TipDot`, `Barrel1Dot`, `Barrel2Dot` | Ellipse | PEN group — live button-state dots (Tip / B1 / B2); TipDot green only while the tip is down |
| `RibbonAzLabel` / `RibbonAltLabel` / `RibbonTxLabel` / `RibbonTyLabel` | TextBlock | PEN group — live orientation readouts (Az / Alt / TX / TY) in a fixed-width 2×2 grid (Az/Alt, then TX/TY) |
| `reading_hover_z` | LabeledReading | PEN group — pen hover height (raw WinTab `Z`). WinTab only; shows "-" on backends without `PenCapabilities.ZHeight`. Blanks to "--" when the pen is not present |
| `reading_pressure_raw` / `reading_pressure_smooth` / `reading_pen_rate` | LabeledReading | PEN PRESSURE group — raw driver integer / smoothed (moving avg) / pen packets/s. Fixed-width tabular value slots |
| `reading_pressure_norm` | LabeledReading | PEN PRESSURE group — normalized 0–100% (laid out directly under Raw) |
| `pressureBar` | ProgressBar | PEN PRESSURE group — visual bar of `NormalizedPressure * 100` |

All PEN and PEN PRESSURE live readouts blank to a placeholder (`--`) when the pen is not present (no recent packets and tip up), so a lifted pen never leaves stale values; the gauge resets to 0.

In **Accumulator mode** the three PEN PRESSURE value slots and the SCALE PRESSURE `reading_phys_pressure` slot are tinted live by the under/at-or-over classification (`AccumulatorController.IsAtOrOver(raw)`): very light blue under the threshold, very light amber at/over it, via `LabeledReading.ValueBackground` (which also forces dark `#222` value text for contrast). Driven by `ApplyAccumulatorPressureTint` from the pen tick; cleared outside Accumulator mode or when the pen lifts.
| `reading_phys_pressure` | LabeledReading | SCALE PRESSURE group — latest scale gf |
| `reading_scale_rate` | LabeledReading | SCALE PRESSURE group — scale readings/s |
| `comboBox_view_mode` | ComboBox | MODE group — mode picker (**Curve** / **Time series** / **Accumulator**); selects which centre chart + right panel are visible via `SetActiveTab()` |
| `group_mode_curve` | StackPanel | MODE group — Curve/Time series row (`IsVisible` when curve-like); holds the auto-capture `btn_stability_enable` Start toggle plus `chk_live_follow` (Curve) and `chk_capture_overlay` (Time series) |
| `group_mode_accumulator` | StackPanel | MODE group — Accumulator row (`IsVisible` only in Accumulator mode); holds the **Measure** target picker plus `btn_accumulator_enable` / `btn_accumulator_clear` |
| `chk_live_follow` | CheckBox | MODE group — "Follow live": auto zoom/pan to keep the last ~1 s of live points in view (shown in Curve mode) |
| `chk_capture_overlay` | CheckBox | MODE group — "Overlay traces": dual-y-axis single chart (on) vs two stacked charts (off) for Time series (shown in Time series mode) |
| `group_curve_capture` | RibbonGroup | **AUTO-CAPTURE** — `IsVisible=False`, shown in both Curve and Time series modes. Holds the **Edit…** parameters flyout + settings summary (the Start toggle moved to the MODE group) |
| `btn_stability_enable` | Button | Auto-capture toggle (gates feeding the stability controller); label "Start" / "Stop". Lives in the **MODE** group's `group_mode_curve` row |
| *(Edit… button, no x:Name)* | Button + `Button.Flyout` | Opens a flyout of stability detection parameters (below) |
| `comboBox_tolerancePreset` | ComboBox | Flyout — tolerance preset (LOW / MEDIUM / HIGH); sets pen + scale tolerances together |
| `slider_penTolerance` / `slider_scaleTolerance` / `slider_stableDuration` / `slider_minGap` | Slider | Flyout — stability params; `OnStabilitySliderChanged` updates controller + label |
| `label_penTolerance` / `label_scaleTolerance` / `label_stableDuration` / `label_minGap` | TextBlock | Flyout — current value of each slider |
| `txt_curve_settings` | TextBlock | One-line summary of the current curve auto-capture settings |
| `group_accumulator_settings` | RibbonGroup | **ACCUMULATOR SETTINGS** — `IsVisible=False`, shown only in Accumulator mode. Holds the **Range** and **Bucket** controls |
| `txt_accum_desc` | TextBlock | Target-aware description line ("IAF…" or "Max pressure…"). In the right-pane Accumulator readouts card (moved from the old ACCUMULATOR ribbon group) |
| `comboBox_accum_target` | ComboBox | **MEASURE** picker — "IAF (activation)" or "Max pressure (100%)". Switches the threshold + that target's range/buckets/data (each target is kept independently). In the **MODE** group's `group_mode_accumulator` row |
| `numeric_accum_min` / `numeric_accum_max` | NumericUpDown | Force range (gf) over which buckets are accumulated. Per-target defaults (IAF 0/10, Max 0/500) and step (IAF 1 gf, Max 50 gf). Editable by typing, arrows, or mouse-wheel (Shift = ×5) |
| `comboBox_accum_bucket` | ComboBox | Bucket width in gf, populated from the active target's set (IAF 1/0.5/0.25/0.2/0.1, default 0.5; Max 50/25/10/5, default 25) |
| `btn_accumulator_enable` | Button | Accumulator toggle (gates feeding the accumulator); label "Start" / "Stop". In the **MODE** group's `group_mode_accumulator` row |
| `btn_accumulator_clear` | Button | "Clear" — wipes the active target's accumulated bucket data. In the **MODE** group's `group_mode_accumulator` row |

### Centre + right-pane → role

| `x:Name` | Type | Role |
|---|---|---|
| `stabilityPlotView` | `sp:AvaPlot` | Curve scatter chart (shown in Curve mode). Top of the overlap stack; default-visible |
| `accumPlotView` | `sp:AvaPlot` | Accumulator chart (shown in Accumulator mode). `IsVisible=False` until Accumulator mode. Draws activation-% markers (sized by sample count) + a dotted 50% reference line + a **live vertical physical-force line** at the current scale reading (matches Curve mode; tracks the scale whether or not accumulation is running); X = force gf, Y = at-or-over %. No fit curve or estimate line is drawn — the threshold is read off the per-bucket **%** column. **Right-clicking a node** deletes that bucket's data (`TryDeleteAccumulatorNodeAt` → `AccumulatorController.ClearBucket`); a right-click on empty chart area still resets the axes |
| `monitorView` / `monitorPenPlot` / `monitorScalePlot` | Grid + 2× `sp:AvaPlot` | Time series view (shown in Time series mode) — a 2-row Grid of two stacked live charts (pen normalized on top, scale gf on bottom). `IsVisible=False` until Time series mode. 10-second rolling window; pan/zoom disabled, right-click resets to the rolling window. Stability captures are marked with red dots on the traces |
| `PenInputSurface` | Border | Transparent overlay, always on top; `AvaloniaPointerSession` attaches here. Must stay a plain Border with no interactive children — see [`ARCHITECTURE.md`](ARCHITECTURE.md#peninputsurface) |
| `panel_right_stability` | DockPanel | Right pane — stability captures (shared by Curve and Time series modes; default-visible). Holds one `CaptureListSection` |
| `panel_right_accumulator` | DockPanel | Right pane — Accumulator (`IsVisible=False` until Accumulator mode). Holds the accumulator readouts, `txt_accum_status`, and the "BUCKETS" `CaptureListSection` |
| `CaptureListSection` (unnamed Curve / unnamed "BUCKETS") | Templated control | Shared capture layout: **actions (buttons) → meta (counts) → body (list)**. The `Body` list takes all remaining vertical space |
| `btn_stability_record` | Button | Curve actions — force-capture the current `(gf, smoothed %)` pair, bypassing detection |
| `btn_stability_sort` | SortToggleButton | Curve actions — toggle list sort direction (display only) |
| *(Edit… button, no x:Name)* | Button | Curve actions — `btn_stability_edit_Click`; opens the [edit dialog](#stabilityeditwindow) |
| *(Clear All / Clear Dots / Save… / Load…, no x:Name)* | Button | Curve actions — `btn_stability_clear_Click` (wipe recorded captures) / `btn_stability_clear_raw_Click` ("Clear Dots" — clears the temporary grey raw scatter, keeps recorded captures) / `btn_stability_save_Click` / `btn_stability_load_Click` |
| `reading_stability_unique` | LabeledReading | Curve meta — distinct capture count (after dedup); caption "Count:". (The old "Total:" readout was removed.) |
| `listBox_stability_captures` | ListBox | Curve body — one `EstimateCard` per `StabilityCapture`: `#N`, segments (gf → %, `×Count`), ✕ delete (`btn_stability_card_delete_Click`) |
| `reading_accum_samples` | LabeledReading | Accumulator readout — total accumulated sample count ("Samples:"). (The former `reading_accum_estimate` "Est. IAF/Max" readout was removed — the threshold is read off the BUCKETS **%** column.) |
| `txt_accum_status` | TextBlock | Accumulator status line (current run/accumulation state) |
| `listBox_accum_table` | ListBox | "BUCKETS" body — per-bucket table: fixed columns **PHYS / UNDER / OVER / %**, plus out-of-range "< min" / "≥ max" rows. The headers are target-agnostic (the per-target threshold meaning lives in `txt_accum_desc` above the table). Rows with ≥ 50 samples are tinted by the % value (≤20% → very light blue, ≥80% → very light amber); otherwise zebra striping. The active cell is highlighted orange. **Right-clicking a row** erases its data (`accum_row_PointerPressed` → `ClearBucket` / `ClearBelow` / `ClearAbove`). The BUCKETS section is docked left at a fixed 320 px; its columns (header and rows in step) are 124 / 62 / 62 / 52 px, PHYS sized to fit "1995.00 < 2000.00" at 13 px |
| READINGS `CaptureListSection` | Templated control | Docked left after BUCKETS, 310 px (iaf / max). A column of reading cards. Buttons New card (**N**), `btn_readings_record` (**Enter**: into the current card's slot for the page; creates a card if there are none; a filled slot is refused, never overwritten), `btn_readings_record_crossing` (**Shift+Enter**: the same, recording `RangeOverviewData.ShownCrossing50()` — the chart header's `≈` value — with source `crossing`, stored as `iafSource` / `maxSource`; scale needn't be live), `btn_readings_drift` (**T**, drift-correct the last recorded value once: `ReadingsLog.DriftCorrect`, offset stored as `iafOffset` / `maxOffset`), `btn_readings_undo` (**Ctrl+Z**: correction → value → card creation / duplicate / delete / erase), Copy (Markdown `# / ID / IAF / Max`: plain final values, drift-corrected where corrected, no markers or footnotes — another tool parses it), `btn_readings_clear` (flyout confirm). Model `Model/ReadingsLog.cs` (`ReadingCard`: ID, IAF, Max + offsets; current card; undo; Markdown; `readings.json` next to `settings.json`, `{ current, cards }`, migrating the earlier `rows` table format); code in `MainWindow.Readings.cs` (`NewReadingCard` / `RecordReading` / `DriftCorrectReading` / `UndoReading` return null or a reason, ready for remote actions). Records `_physicalPressure` only while `CurrentScaleHealth()` is Live; kind from the page (iaf → IAF, max → Max) |
| `listBox_readings` | ListBox | READINGS body — one `ViewModels/ReadingCardView` per card, rebuilt from the log after each change. Card: row 1 a **⋯** `Button.card-menu` (MenuFlyout: **Duplicate** → `ReadingsLog.Duplicate`, copy inserted after and made current; **Delete** → `ReadingsLog.Delete`, no confirm, undoable; **Erase IAF** / **Erase Max** → `ReadingsLog.Erase`, empties the slot as if never recorded (value, offset, source), enabled by `HasIaf` / `HasMax`, undoable; clicking ⋯ makes the card current), the pen **ID** (inventory number, monospace semi-bold, `—` when empty; double-click to edit in place) and `#n`; row 2 **IAF (gf)** and **MAX (gf)**, values at 21 px. Selection = the current card (click to change; updated in place, saved): accent border + `ReadingsCurrentRowBrush`. A just-recorded value flashes `ReadingsFlashBrush` for 1 s; a drift-corrected value is drawn in `ReadingsCorrectedBrush` with a trailing `*` and a tooltip with the sum; a crossing value has a small `c` (`TextBlock.readings-source`) and the tooltip "From the 50% crossing value" (theme brushes in `App.axaml`). `txt_readings_status` below shows brief notes (3 s) |
| `slider_accum_min_count` / `txt_accum_min_count` | Slider + TextBlock | ANALYSIS group — **Min count** (0–20, step 1, default 10): chart-only filter. `UpdateRangeOverview` passes it as `RangeOverviewData.MinCount`; the chart draws `ShownUnder` / `ShownOver` (a count below it reads as 0, per category, also for below / above). The BUCKETS table and its tints stay exact. Shared by iaf / max, saved as `UserSettings.AccumulatorMinCount`, reported as remote `state.minCount` |
| `seg_range_overview` | ListBox (`segmented`) | Tab strip above the range overview: **Zoom strip** / **Curve** / **Minimap**. Sets `chart_range_overview.Variant`; the choice is saved as `UserSettings.RangeOverviewTab` (`"zoom"` / `"curve"` / `"minimap"`) and restored by `InitRangeOverviewTabs`. The Stream Deck **Overview Chart** key cycles it (`overview.cycle` → `ICaptureSurface.CycleRangeOverview`, which selects the next item here); a change raises the remote `state.overview` |
| `chart_range_overview` | `RangeOverviewChart` | Live range overview right of the BUCKETS table (iaf / max). A custom `Control` drawn in `Render` (like `RangeSlider`) on its own card background (theme brushes `RangeChartBackgroundBrush` / `RangeChartTrackBrush` / `RangeUnderBrush` / `RangeOverBrush` / `RangeMidBrush` in `App.axaml`). Fed a `RangeOverviewData` snapshot by `UpdateRangeOverview` from `UpdateAccumulatorData` (each throttled refresh, Clear, range / bucket / target change). Full scale = `AccumSliderScale` + `RangeMath.EnsureContains` (as the Range slider). Maths (scale mapping, % over, 50% crossing, ticks, diverging colour) in `Model/RangeOverview.cs` (`RangeOverviewMath`). Hover shows a cell's counts as a tooltip. Design reference: `docs/design/range-overview-mockup.html` |

---

## StabilityEditWindow

```
┌─────────────────────────────────────────────────────────────────────────┐
│ txt_status   "N captures | M ⚠ non-monotonic — select items to delete"  │
├──────────────────────────────────────────────┬──────────────────────────┤
│                                              │                          │
│   editPlotView (AvaPlot)                     │  listBox_edit            │
│   - Blue dots  = clean captures              │  - Multiple selection    │
│   - Orange     = monotonic violators         │  - Orange row bg for     │
│   - Red ◆      = currently selected          │    violators             │
│                                              │  - Right-click row =     │
│   - Click within 15px of a dot to select     │    delete immediately    │
│   - Ctrl+click to toggle selection           │    (multi-select via     │
│   - Wheel zoom / RMB-reset                   │     button or click)     │
│                                              │                          │
├──────────────────────────────────────────────┴──────────────────────────┤
│ btn_delete_selected ("Delete Selected (N)")  Done   Cancel              │
└─────────────────────────────────────────────────────────────────────────┘
```

Closes with `Close(_captures)` on Done (returns survivors) or `Close(null)` on Cancel.

---

## MetadataEditWindow

```
┌──────────────────────────────────────────────────┐
│                                                  │
│   ScrollViewer                                   │
│     Brand:        [ field_brand        ]         │
│     Pen:          [ field_pen          ]         │
│     Pen family:   [ field_penfamily    ]         │
│     Inventory ID: [ field_inventoryid  ]         │
│     Date:         [ field_date         ]         │
│     User:         [ field_user         ]         │
│     Tablet:       [ field_tablet       ]         │
│     Driver:       [ field_driver       ]         │
│     OS:           [ field_os           ]         │
│     Tags:         [ field_tags         ]         │
│     Notes:        [ textBox_notes      ]         │
│                                                  │
├──────────────────────────────────────────────────┤
│                                Done    Cancel    │
└──────────────────────────────────────────────────┘
```

Done returns the edited `SessionMetadata`; Cancel and `Esc` return null. The metadata is reused by the Curve snapshot save (and shown in the chart title).

---

## OptionsWindow

Modal **Tools ▸ Options** dialog (`btn_options_Click` → `ShowDialog<AppOptions?>`).

```
┌──────────────────────────────────────────────────┐
│   ACCUMULATOR                                    │
│     [x] chk_scale_lag        Apply scale-lag comp (… ms)│
│         (explanatory caption)                    │
│     [ ] chk_require_proximity  Only record while pen…  │
│         (explanatory caption)                    │
├──────────────────────────────────────────────────┤
│                                Done    Cancel    │
└──────────────────────────────────────────────────┘
```

Edits a copy of [`AppOptions`](../PenPressureProfiler/Model/AppOptions.cs); **Done** returns it (MainWindow applies via `SetScaleLagComp` and `_accumRequireProximity`), **Cancel** / `Esc` return null. `chk_scale_lag` is the Accumulator scale-lag toggle (label's "… ms" filled from `ScaleSessionManager.ResponseLagMs`, on by default); `chk_require_proximity` gates Accumulator recording on pen proximity (`AppOptions.AccumulatorRequirePenProximity`, **off** by default = record regardless). This dialog is the home for future app options.
