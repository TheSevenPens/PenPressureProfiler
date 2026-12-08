# PenPressureProfiler — User Manual

PenPressureProfiler measures and records the relationship between the **physical
force** applied to a drawing-tablet pen (measured by a digital scale) and the
**logical pressure** reported by the tablet driver. The result is a pressure
response **curve** — how the driver maps physical force to a 0–100% value — plus
the **activation force** (IAF), the force at which the pen first turns on.

Terms used here are defined in [GLOSSARY.md](GLOSSARY.md).

---

## Hardware Setup

```
  Drawing Tablet
  ┌─────────────┐
  │             │  ← place flat on the scale
  └─────────────┘
  ┌─────────────┐
  │  Digital    │  ← scale connected to PC via serial/USB
  │  Scale      │
  └─────────────┘
```

1. Place the **drawing tablet flat on the digital scale**.
2. Connect the scale to the PC via its serial/USB cable (9600 baud).
3. Connect the tablet to the PC normally (driver installed).
4. Launch PenPressureProfiler.

**Tested scale:** U.S. Solid USS-DBS86-5 balance (9600 baud). The app reads
weights from it, but this scale doesn't accept commands over serial — tare and
zero must be done with the scale's own buttons. (The Scale page shows the same
note.)

---

## Interface Overview

```
┌─ Menu bar:  Edit | Help ───────────────────────────────────────────────────┐
├─ Ribbon:  DEVICES | PEN | PEN PRESSURE | SCALE PRESSURE | MODE | <mode> ─────┤
├──────────────────────────────────────────────┬─────────────────────────────┤
│ Centre: chart (follows MODE)                  │ Right: captures pane         │
└──────────────────────────────────────────────┴─────────────────────────────┘
```

There is no longer a left sidebar — all live readouts and controls live in the
ribbon. The window has two working areas: the **centre chart** and the **right
captures pane**, both driven by the ribbon **MODE** dropdown.

See [UI_MAP.md](UI_MAP.md) for the named-control inventory.

---

## Menu bar

| Menu | Item | Action |
|---|---|---|
| **Edit** | **Metadata…** | Open the [metadata dialog](#metadata-dialog) (pen/tablet/session details) |
| **Tools** | **Measure Scale Lag…** | Open the [Measure Scale Lag dialog](#measure-scale-lag-dialog) (pen→scale response lag) |
| **Tools** | **Options…** | Open the Options dialog (Accumulator scale-lag compensation + "only record while pen in proximity") |
| **Chart** | **Save Image as PNG…** | Save the active chart as a PNG file |
| **Chart** | **Copy Image to Clipboard** | Copy the active chart image to the clipboard (paste into docs, chat, an image editor) |
| **Help** | **About** | Version + links to the GitHub repo and README |

---

## Ribbon

Always-visible live state plus the mode controls. Left to right:

| Section | Contents |
|---|---|
| **DEVICES** | **Tablet** backend picker (`ApiCombo`) · **Scale** COM-port picker + **Start/Stop** · **Logging** Start/Stop + 📁 (open log folder) |
| **PEN** | Proximity dot (in-range: **Proximity / Out**) · Tip / B1 / B2 button dots · Azimuth · Altitude · TiltX · TiltY · **Hover Z** (WinTab hover height; "-" on other backends) |
| **PEN PRESSURE** | **Raw** (driver integer) · **Norm** (0–100%) · **Smoothed** (200-sample moving average) · **Pen rate** (packets/s) · a pressure gauge. *(All blank to `--` when the pen is lifted away.)* |
| **SCALE PRESSURE** | **Phys pressure (gf)** · **Scale rate** (readings/s) |
| **MODE** | The mode dropdown (**Curve** / **Time series** / **Accumulator**), plus the active mode's primary controls below it: **Curve / Time series** → the auto-capture **Start/Stop** toggle + the per-mode option (Follow live / Overlay traces); **Accumulator** → the **Measure** target picker (**IAF** / **Max pressure**) + **Start/Stop** + **Clear**. (Accumulator's scale-lag compensation and proximity gate live in **Tools ▸ Options**.) |
| **AUTO-CAPTURE** *(Curve and Time series)* | An **Edit…** flyout of detection parameters and a one-line settings summary. (The auto-capture **Start/Stop** toggle moved to the MODE group.) |
| **ACCUMULATOR SETTINGS** *(Accumulator only)* | **Range (gf)** min/max number boxes and a **Bucket size** picker. |

### Backends (Tablet picker)

| Backend | When to use |
|---|---|
| **WinTab** | Tablets in WinTab mode (most Wacom / XP-Pen / Huion). |
| **WM_POINTER (Avalonia)** | Tablets in Windows Ink mode. The pen must be over the centre chart for the app to receive events. |

### Logging

The Logging Start/Stop appends two timestamped CSVs to
`Documents\PenPressureProfiler\Logs\`:

- `pen_YYYY-MM-DD_HHmmss.csv` — pen state (~60 Hz)
- `scale_YYYY-MM-DD_HHmmss.csv` — scale readings as they arrive

---

## Modes

The **MODE** dropdown selects what the centre chart and right pane do:

| MODE | Purpose |
|---|---|
| **Curve** | Record `(physical gf → logical %)` points across the whole range — the pressure response curve, shown as a scatter plot. |
| **Time series** | Watch live scrolling pen and scale traces over a rolling window while recording the same stability captures as Curve. |
| **Accumulator** | Estimate a force threshold by bucketing scale samples and finding where the pen crosses it. A **Measure** picker selects **IAF** (force to first turn on) or **Max pressure** (force to reach 100%). |

**Curve** and **Time series** are two views of the same recording workflow: they
share the captures pane and the AUTO-CAPTURE controls, and differ only in what
the centre chart shows. **Accumulator** is a separate workflow.

---

## Curve mode

Curve mode records stable `(gf, %)` pairs — automatically when both signals hold
steady, or manually with **Record**.

### Centre chart (Curve)

The centre chart is a scatter plot of physical force gf (x) vs logical % (y):
grey raw-pair stream, blue stable captures, a red tolerance box around the live
point, and a live crosshair.

**Per-mode option (MODE section, second row).**

| Option | Effect |
|---|---|
| **Follow live** | Auto zoom/pan to keep the last ~1 s of live points in view. |

### Auto-capture (MODE Start + AUTO-CAPTURE ribbon section)

The **Start/Stop** toggle is in the **MODE** group; the **Edit…** parameter flyout
and settings summary are in the **AUTO-CAPTURE** group.

1. Select a COM port (DEVICES → Scale). **Start** also starts the scale if it
   isn't already reading.
2. Click **Start** (MODE group) to feed pen/scale data to the stability detector.
3. Press the pen at various pressures, dwelling briefly at each level.
4. A pair is captured when **all** hold:
   - pen normalized pressure varied by ≤ **Pen tolerance** in the recent window,
   - scale force varied by ≤ **Scale tolerance** in the recent window,
   - both were steady for at least **Stable duration** ms, and
   - at least **Min capture gap** ms passed since the last capture.

The recorded logical value is the **smoothed** pen pressure (the Smoothed
readout) at the moment of capture — the same value **Record** stores and the live
crosshair shows, so auto- and manual captures are consistent. (Detection still
uses the raw normalized window; only the stored value is smoothed.)

**Dedup count.** A new capture within tolerance of an existing one increments
that capture's **count** (shown as `×N`) instead of duplicating it.

**Parameters (Edit… flyout).** The **Edit…** button opens a drop-down with:

| Control | Default | Effect |
|---|---|---|
| Tolerance preset | LOW | LOW / MEDIUM / HIGH — sets pen+scale tolerances together (MEDIUM = 1.25% / 5 gf, HIGH = 2.5% / 10 gf) |
| Pen tolerance | 0.5% | Allowed spread of normalized pen pressure |
| Scale tolerance | 0.25 gf | Allowed spread of scale force |
| Stable duration | 500 ms | How long both signals must be steady |
| Min capture gap | 500 ms | Minimum gap between captures |

The current values are summarized on two lines below the Start/Edit row.

### Captures pane (Curve and Time series)

The captures pane is shared by Curve and Time series modes.

| Control | Action |
|---|---|
| **Record** | Force-capture the current `(gf, smoothed %)` pair, bypassing detection. Also starts the scale if idle. |
| **↑/↓ sort** | Toggle list sort direction (display only). |
| **Edit…** | Open the [edit dialog](#edit-dialog) to review / delete captures. |
| **Clear Dots** *(Curve)* | Clear the temporary grey raw dots from the chart, keeping recorded captures (and the current zoom). |
| **Clear All** | Remove all captures + raw scatter. |
| **Save… / Load…** | Save / load a capture snapshot as JSON (drag-drop a `.json` onto the window to load). |
| **Count:** | Count of distinct capture points. |

Each row shows `#N   <gf> gf → <%>%   ×count`.

---

## Time series mode

Time series mode shares the recording workflow and captures pane with Curve mode
— the same stability captures, **Record** button, and AUTO-CAPTURE controls — but
shows live scrolling traces instead of a scatter plot.

### Centre chart (Time series)

Live scrolling traces (pen normalized + scale gf) over a 10 s window, EKG-style,
with horizontal tolerance bands. Each stability capture drops a **red dot** on
both the pen and scale traces, marking where it happened.

**Per-mode option (MODE section, second row).**

| Option | Effect |
|---|---|
| **Overlay traces** | One chart with dual y-axes (on) vs two stacked charts (off). |

### Auto-capture and captures pane

Identical to Curve mode — see [Auto-capture](#auto-capture-auto-capture-ribbon-section)
and [Captures pane](#captures-pane-curve-and-time-series) above.

---

## Accumulator mode

Accumulator locates a **force threshold** statistically. Instead of capturing
individual sweeps, it accumulates statistics over many samples: while running,
each scale reading is sorted into a **force bucket**, and that bucket's **under**
or **at-or-over** counter is incremented depending on whether the pen is below or
at/over the target's threshold at that instant. The force where "at-or-over"
overtakes "under" is the threshold. By default every scale sample is recorded;
enabling **Only record while pen is in proximity** in **Tools ▸ Options** drops
readings taken with the pen lifted away, so the tablet's resting weight on the
scale doesn't pollute the buckets.

A **Measure** picker chooses the target (each remembers its own range, buckets,
and data):

| Target | Measures | "at-or-over" means |
|---|---|---|
| **IAF** | initial activation force — where the pen first turns on | pen **> 0%** |
| **Max pressure** | the force at which the pen reaches 100% | pen **at 100%** (raw = driver max) |

Read the threshold off the **BUCKETS** table's **%** column: it climbs from 0%
to 100% across the force range, and the bucket where it crosses **~50%** is the
threshold force. Sweeping the pen force up and down across the range repeatedly
fills the buckets and sharpens the transition. (Max pressure won't show a
transition for a pen that never reaches 100%.)

### Configuration (MODE / ACCUMULATOR SETTINGS ribbon sections)

| Control | Default | Effect |
|---|---|---|
| **Measure** | IAF | Target: **IAF** or **Max pressure**. Each target keeps its own range, buckets, and accumulated data — switching just shows the other. |
| **Range (gf)** min / max | IAF 0 / 10, Max 0 / 500 | The `[min, max)` force window split into buckets. Edit by typing, the arrows, or the **mouse-wheel** (hold **Shift** for ×5). The arrow/wheel step scales with the target (1 gf for IAF, 50 gf for Max). |
| **Bucket size** | IAF 0.5 gf, Max 25 gf | Bucket width, from the target's set (IAF **1 / 0.5 / 0.25 / 0.2 / 0.1**; Max **200 / 100 / 50 / 25 / 10 / 5**). Finer buckets need more samples to fill. |
| **Start / Stop** | — | Begin / pause accumulation (also starts the scale if idle). |
| **Clear** | — | Reset the active target's bucket counts and fit. |

Samples outside the range are not discarded — they are counted in dedicated
**below** (`< min`) and **above** (`≥ max`) buckets.

**Changing the bucket size or the range never clears the data.** Each target
counts its samples in fine bins across the whole force scale (0.05 gf for IAF,
5 gf for Max), and the table and charts add those bins up for whatever range and
bucket size you choose. Moving the range re-sorts the samples you already have:
samples that were outside the old range show up in their buckets once the new
range covers them. Only **Clear** (or right-click erasing) removes data. Range
edges snap to that grid (they always do when set with Center / Width).

Save / Load stores both targets with their fine bins (file version 3). Older
files (version 1 / 2, which kept counts per bucket size for one range) still
load: the app uses the finest bucket size in the file and puts each bucket's
counts at that bucket's centre. They then show exactly as saved at that size or
a coarser one; at a finer size each saved bucket appears in its middle
sub-bucket (the file has no finer detail). Their below / above totals stay
outside whatever range you set later, because the file doesn't say at what force
those samples were.

### Scale-lag compensation

The scale responds more slowly than the tablet, so a raw sample can pair a fresh
pen state with a stale force. With **Apply scale-lag comp** on (the default), the
pen feed is time-shifted to the scale by the measured response lag (**245 ms**).
The toggle lives in **Tools ▸ Options**. Measure your own lag with **Tools ▸
Measure Scale Lag** (see below). Turn it off to compare uncompensated results.

### Workflow

1. Select a COM port. **Start** starts the scale if needed.
2. MODE → **Accumulator**.
3. Pick the **Measure** target (IAF or Max pressure).
4. Set the **Range (gf)** and **Bucket size** for the region you're profiling.
   The live vertical force line on the chart (see below) shows where the pen
   currently is — handy for centring the range before you start.
5. Click **Start**.
6. Slowly sweep the pen force **up and down across the range repeatedly**, so
   each bucket collects both under and at-or-over samples.
7. Watch the markers and the **%** column settle, then click **Stop**.
8. Use **Clear** to start a fresh run.

### Centre chart (Accumulator)

The chart plots **physical force (gf)** on the x-axis and **at-or-over %** on the
y-axis:

- one **marker per bucket** at its at-or-over fraction (0–100%), sized by how
  many samples fell in that bucket,
- a dotted **50%** reference line, and
- a **live vertical force line** at the current scale reading (like Curve mode's
  pressure line) — it tracks the scale whether or not accumulation is running.

No fitted curve or estimate line is drawn — read the threshold off the BUCKETS
**%** column (below).

### Right pane (Accumulator)

A **Samples** readout plus a per-bucket table:

| Readout | Meaning |
|---|---|
| **Samples** | Total scale samples accumulated this run. |

The **BUCKETS** table lists one row per bucket, with four fixed columns (the
per-target meaning of the threshold is in the description line above the table):

| Column | Meaning |
|---|---|
| **PHYS** | The bucket's force range (e.g. `0.50 < 1.00`). |
| **UNDER** | Samples where the pen was below the threshold (pen off for IAF, below 100% for Max pressure). |
| **OVER** | Samples where the pen was at or over the threshold (pen on / at 100%). |
| **%** | At-or-over fraction for the bucket — the threshold is the force where this crosses ~50%. |

Out-of-range samples appear in dedicated **`< min`** and **`≥ max`** rows.

Rows with **≥ 50** total samples are tinted by their **%** — **≤ 20%** (mostly
under) shows a very light blue, **≥ 80%** (mostly at-or-over) a very light
amber; other rows use plain zebra striping. The cell that just changed is
highlighted orange. (Blue and amber, rather than blue and purple, stay distinct
for red-green colour-blind readers.)

### Readings (right of the BUCKETS table)

**READINGS** is a column of **reading cards**, one per pen. Each card shows the
pen's **ID** — your own inventory number, e.g. `HUP.0002` (`—` until you enter
one) — over its **IAF (gf)** and **Max (gf)**. The cards are saved
automatically (`%LOCALAPPDATA%\PenPressureProfiler\readings.json`) and survive
restarts.

- **New card** (or **N**) adds an empty card at the bottom and makes it the
  **current** card (accent border). Click any card to make it current.
- **Record** (or **Enter**) stores the scale's live reading in the current
  card: as **IAF** on the iaf page (rounded to 0.01 gf), as **Max** on the max
  page (rounded to 0.1 gf). With no cards yet, it makes one first. A value
  already on the card is never overwritten: you get *IAF already recorded on
  this card — press N for a new card*. It only records while the scale is live
  (reading, no error, a reading in the last second); otherwise it shows
  *Scale not live — not recorded*. The value just recorded flashes briefly.
- **Record crossing** (or **Shift+Enter**) records the range overview's **50%
  crossing value** instead — the `≈ x gf` the chart header shows, where % over
  first rises through 50% (same counts and Min count filter as the chart). Same
  rules as Record (current card, no overwrite, rounding), but the scale needn't
  be live; with no crossing showing you get *No crossing value right now — not
  recorded*. Such values carry a small **c** after them, and the tooltip says
  *From the 50% crossing value*.
- The **⋯** button at the top right of a card opens a menu:
  - **Duplicate** inserts a copy right after it (ID, values, drift corrections
    and crossing marks included) and makes the copy current.
  - **Delete** removes the card at once, with no confirmation: *Card #n deleted
    — Ctrl+Z to undo*. If it was current, the next card becomes current (the
    previous one if it was the last).
  - **Erase IAF** / **Erase Max** empty that value as if you had never
    recorded it: its drift correction and crossing mark go too, and you can
    record into the slot again. Greyed out when the slot is empty. If it was
    the last recorded value, **T** has nothing to correct until you record
    another. *IAF erased from card #n — Ctrl+Z to undo*.
- **Double-click the ID** to edit it (Enter keeps, Esc cancels), on any card,
  with or without readings.
- **Drift-correct** (or **T**) fixes scale drift: after lifting the pen, if the
  scale doesn't read 0, it subtracts the live scale reading from the **last
  recorded** reading (e.g. 10.60 − 3.10 = 7.50). Corrected values show in teal
  with a trailing `*`, and the tooltip shows the sum. Each reading can be
  corrected **once**: trying again shows *Already drift-corrected*. The result
  isn't clamped, so a correction bigger than the reading gives a negative value.
- **Undo** (or **Ctrl+Z**) reverts the last change, newest first: a drift
  correction (back to the recorded value, correctable again), a recorded value,
  a new or duplicated card (removing it), a deleted card (back in its place,
  made current), or an erased value (back with its correction and mark). This
  session only; ID edits aren't undone.
- **Copy** puts the cards on the clipboard as a Markdown table (`# | ID | IAF |
  Max`), with `—` for empty values. It holds just the final numbers (drift
  corrections already applied), with no `*`, crossing marks or notes, so other
  tools can read it. The marks stay on the cards on screen.
- **Clear all…** deletes every card after you confirm.

A readings file from the earlier table version is converted on load: each row
becomes a card with its values and an empty ID.

The keys work on the iaf and max pages only, not while typing in a field (the
same rules as **Space** / **Delete**); they're listed on the Settings page.
With the Stream Deck plugin, the **Record Scale Reading**, **Record Crossing
Value**, **New Reading Card** and **Drift Correct** keys do the same as Enter,
Shift+Enter, N and T, and briefly show the result on the key.

### Range overview (right of the table)

To the right of the BUCKETS table and the READINGS cards is a live **range overview**: where your
focus range sits on the full force scale (0–30 gf for IAF, 0–1000 gf for Max,
wider if the range goes past it), and how **% at-or-over** runs through it.
Pick one of three drawings with the tabs above it; the app remembers your
choice.

- **Zoom strip** — a thin full-scale track with the range outlined and painted
  bucket by bucket, opening (funnel) into a strip with one cell per bucket,
  coloured by % at-or-over and labelled when wide enough. A bar underneath
  shows how many samples fell below, within and above the range.
- **Curve** — % at-or-over per bucket plotted on the full-scale axis, dot size
  by sample count; the range is a shaded band.
- **Minimap** — a small full-scale bar with the range on it, over a stacked
  histogram of under (blue) and at-or-over (amber) counts per bucket.

Colours run **blue** (mostly under) → **grey** (50%) → **amber** (mostly
at-or-over). Outside the range the app keeps only one total for each side, so
the below / above zones are drawn as single **hatched** blocks. The
**50% crossing** — where % at-or-over first rises through 50%, interpolated
between the two bucket centres (buckets with fewer than 15 samples are
skipped) — is marked and printed in gf. The current scale reading shows as a
needle whose dot is blue (pen under the threshold) or amber (at or over). The
cell the last sample landed in is outlined. Hover a cell, dot or bar for its
under / over counts.

**Min count** (ribbon ANALYSIS group, 0–20, default 10, shared by IAF and Max)
hides spurious readings in the chart. In each bucket, and in the below / above
totals, an **Under** or **Over** count smaller than this is treated as 0, each
on its own. So a bucket with 300 under and 3 stray over shows as 0% over, and a
bucket where both counts are under the limit is drawn empty (no colour, dot,
bar or % label). The 50% crossing is found from these filtered counts. The
**BUCKETS table always shows every count** and its exact %, and the row tints
use the exact counts too. Hovering a cell shows its exact counts, with a note
when some are hidden. The Zoom strip's below / within / above bar counts every
sample (it is about where samples fell, not their classification). Set it to 0
to show everything; the legend says "Hiding counts < N" while it is on.

With the Stream Deck plugin, an **Overview Chart** key cycles the tabs
(Zoom strip → Curve → Minimap) on whichever of IAF or Max is showing, and shows
the current one (see [streamdeck-plugin/README.md](../streamdeck-plugin/README.md)).

### Removing noisy buckets

To clean up a stray reading, **delete a bucket's data**:

- **Right-click a node** on the chart to delete that bucket, or
- **Right-click a row** in the BUCKETS table to erase it (including the
  `< min` / `≥ max` out-of-range rows).

Erasing removes those samples at **every bucket size** (it clears the fine bins
under that bucket). Erasing the `< min` / `≥ max` row removes every sample below
/ above the current range, including ones a wider range would have shown.
There's no undo, so deleted counts are gone — but you can always **Start** again
to re-accumulate.

### Live threshold tint (ribbon)

While Accumulator mode is active, the ribbon's **PEN PRESSURE** and **SCALE
PRESSURE** value readouts are tinted by the current under/at-or-over
classification — **very light blue** when the pen reading is **under** the active
target's threshold, **very light amber** when **at or over** it (the same colours
as the BUCKETS rows). It tracks live as you press, so you can watch the readouts
flip the instant the pen crosses the threshold. The tint clears when you leave
Accumulator mode or lift the pen.

---

## Chart navigation

| Input | Action |
|---|---|
| Scroll wheel | Zoom in / out, centred on the cursor |
| Right-click | Reset axes to the chart's default range. *In Accumulator mode, right-clicking directly on a bucket node deletes that bucket instead* (see [Removing noisy buckets](#removing-noisy-buckets)); a right-click on empty chart area still resets. |

The scatter and Accumulator charts open at a fixed default range; the
time-series view is a fixed rolling window (pan/zoom disabled).

---

## Edit dialog

Open with **Edit…** in the captures pane (Curve or Time series mode). Modal.

- Left: a scatter chart of all captures. Right: a multi-select list.
- **Blue** = monotonic; **orange ⚠** = *monotonic violator* (its % dips below the
  running max of all lower-force captures — a good curve never goes backwards);
  **red ◆** = selected.

| Input | Action |
|---|---|
| Click a chart dot (≤ 15 px) | Select the matching row |
| Ctrl+click a dot | Toggle row selection |
| Right-click a row | Delete it immediately |
| **Delete Selected** | Delete all selected rows |
| **Done** | Apply — return surviving captures |
| **Cancel** | Discard changes |

---

## Metadata dialog

Pen/tablet/session details (**Edit → Metadata…**). **Brand**, **Inventory ID**,
and **Date** appear in the chart title; all fields are written to the JSON on
save. Complete metadata is required before a save (you'll be prompted if a field
is missing).

| Field | Contents |
|---|---|
| Brand / Pen / Pen family | Pen identity |
| Inventory ID | Pen inventory identifier |
| Date / User | Test date (today) / tester (current Windows user) |
| Tablet / Driver / OS | Device + driver + OS (`WINDOWS`) |
| Tags / Notes | Free-form |

---

## Measure Scale Lag dialog

Open with **Tools ▸ Measure Scale Lag**. The scale responds more slowly than the
tablet; this dialog measures that delay so Accumulator can compensate
for it.

1. Tap the pen on the scale roughly **10×**.
2. The dialog reports the **Min / Max / Avg / Median** pen→scale delay (ms) for
   each of three events: **Onset**, **Peak**, and **Release**.

Use the resulting figure as the scale-lag value; the app's built-in compensation
default is **245 ms**.

---

## Log Files

In `Documents\PenPressureProfiler\Logs\`.

**Pen log** (`pen_*.csv`): Timestamp, RawPressure, NormalizedPressure,
SmoothedPressure, Azimuth, Altitude, TiltX, TiltY, TipDown, Barrel1Down,
Barrel2Down.

**Scale log** (`scale_*.csv`): Timestamp, Force_gf (formatted to the scale's
reported resolution), RawLine (the verbatim serial line).

---

## Tips and Notes

- **Sweep slowly and repeatedly** in Accumulator — passing the pen
  force up and down through the range many times fills each bucket with both off
  and on samples and sharpens the **%**-column transition.
- **Scale sample rate (~8–15 Hz)** is the limiting factor for timing; a sharp
  impact's peak may be undersampled.
- **Noise grows at low forces** — tighten tolerances and lengthen the stable
  duration when profiling the activation region.
- The **moving average clears** on any pen-button release, giving a fresh reading
  on the next press.
- A new, finer scale's resolution is preserved end-to-end — readings show as many
  decimals as the device reports.
