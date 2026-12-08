# PenPressureProfiler Stream Deck plugin

Stream Deck keys that start/stop capture and clear data in PenPressureProfiler,
and Stream Deck + dials for the range, bucket size and page.
They talk to the app's localhost control server
([protocol](../docs/remote-control-protocol.md)).

## Actions

All actions are under **PenPressureProfiler** in the Stream Deck action list.
Capture and Page have a **Page** drop-down in their settings: IAF, Max,
Response or Time Series. A key title shows the page. Clear follows whichever
capture page is showing; Adjust and Overview Chart follow whichever of IAF or
Max is showing.

| Action      | Press | Key look |
|-------------|-------|----------|
| **Capture** | Start/stop capture on that page. Switches the app to the page first. | Grey ring + red dot when idle; red **REC** while that page is capturing (from any source: mouse, Space, another key). |
| **Page**    | Switch the app to that page. | Window outline; turns blue and filled while that page is showing (however you got there: mouse, keyboard or a key). |
| **Adjust**  | Acts on **whichever of IAF or Max is showing**: no Page setting, and it never switches pages. Settings: **Setting** (Center, Width, Bucket size) and **Direction** (+ / −). One step per press: center 0.5 gf (IAF) / 25 gf (Max), width 1 gf / 50 gf, bucket the next size. Changing center, width or bucket size **keeps the data** (same as in the app). Older keys migrate automatically: 1.2's Range min / Range max become Center / Width (same direction), and a stored page is dropped. | Blue ▲ / orange ▼ arrow; title shows the visible page, setting and value, e.g. "IAF Ctr / 5 gf" or "Max Ctr / 250 gf", live. On other pages it's dimmed ("Ctr / –") and pressing shows ⚠. ⚠ at a limit too. |
| **Overview Chart** | Acts on **whichever of IAF or Max is showing** (no settings; never switches pages). Each press shows the next range overview chart: Zoom strip → Curve → Minimap → Zoom strip, the same as clicking the tabs in the app (and saved the same way, so both stay in sync). | Heat strip over an S-curve; title shows the current chart ("Zoom strip", "Curve", "Minimap"), live. On other pages it's dimmed ("Chart / –") and pressing shows ⚠. |
| **Clear**   | Clears **whichever capture page is showing**, like the app's Delete key: accumulator buckets on IAF / Max, all captures on Response / Time Series. No Page setting, and it never switches pages. Older Clear keys drop their stored page automatically. | Trash can; title "Clear" + the visible page (e.g. "Clear / IAF"); a ✓ flashes on success. On other pages it's dimmed ("Clear / –") and pressing shows ⚠. |
| **Record Scale Reading** | Acts on **whichever of IAF or Max is showing** (no settings; never switches pages). Records the scale's live reading into the current reading card, like Enter in the app (IAF on IAF, Max on Max). Only while the scale is live; never overwrites a filled slot. | Scale icon; title "Rec IAF / Scale". After a press the title shows the recorded value for 2 s with a ✓; the app's refusal (scale not live, slot filled) shows ⚠. Dimmed ("offline") when the app isn't reachable or another page is showing. |
| **Record Crossing Value** | Same, but records the range overview's **50% crossing value** (the "≈ x gf" the chart header shows), like Shift+Enter in the app. Works whenever the chart shows a crossing; the scale needn't be live. | Crossing-curve icon; title "Rec IAF / Crossing". Value / ✓ / ⚠ as above (⚠ when there is no crossing right now). |
| **New Reading Card** | Acts on **whichever of IAF or Max is showing** (no settings; never switches pages). Starts a new, empty reading card and makes it current, like N in the app. | Card with a green +; title "New card". After a press the title shows the new card's number (e.g. "New / #4") for 2 s with a ✓; ⚠ when refused. Dimmed ("offline") when the app isn't reachable or another page is showing. |
| **Drift Correct** | Acts on **whichever of IAF or Max is showing** (no settings; never switches pages). With the pen lifted, subtracts the scale's live reading from the last recorded reading, like T in the app. Once per reading. | Scale with an amber −; title "Drift / IAF". After a press the title shows the corrected value (e.g. "7.50") for 2 s with a ✓; ⚠ when refused (already corrected, nothing recorded, scale not live). Dimmed ("offline") when the app isn't reachable or another page is showing. |

### Dials (Stream Deck +)

Four dial actions, also under **PenPressureProfiler**. Each is its own action,
so drag any of them onto any dial. The touch strip above the dial shows the
live value (updated from any source: mouse, keyboard, keys or dials).

| Dial action | Turn | Push / tap the strip | Touch strip |
|-------------|------|----------------------|-------------|
| **Center Dial** | Moves the range center on **whichever of IAF or Max is showing** (never switches pages). One step per notch: 0.5 gf (IAF) / 25 gf (Max). Keeps the data. | **Centers on the scale's current reading** (clamped to the limits, rounded to 0.01 gf; keeps the data). Only while the scale is live (green dot: reading and data arriving); otherwise ⚠. Fine (1 step per notch) / coarse (5 steps per notch) is the dial's **Steps** setting. | "IAF Center" + "5 gf" (title gets "×5" when coarse) and a bar showing where it sits in 0–30 gf / 0–1000 gf. |
| **Width Dial** | Same for the width: 1 gf / 50 gf per notch. | Toggles fine / coarse (also its **Steps** setting, saved per dial). | "IAF Width" + value + bar (1–30 gf / 50–1000 gf). |
| **Bucket Size Dial** | Next smaller (counter-clockwise) / larger (clockwise) bucket size on the visible IAF / Max page. Keeps the data. | Nothing. | "IAF Bucket" + "0.5 gf" + bar for its place in the picker. |
| **Page Dial** | Next (clockwise) / previous main navigation tab, in the app's order: IAF → Max → Response → Time Series → Scale → Tablet → IAF. About and Settings aren't in the cycle; from them clockwise goes to IAF and counter-clockwise to Tablet. Like the Page keys, **leaving IAF / Max stops the accumulator**. | Nothing. | "Page" + the page showing. |

Several notches in one turn are sent as one command (`"steps"`), so the app
redraws once. At a limit the value stops there; turning further shows ⚠. On
pages other than IAF / Max the center, width and bucket dials are dimmed ("–")
and turning them shows ⚠. Offline, the strip reads "offline" and turning shows ⚠.

When the app isn't running (or the port is wrong) keys dim, their title reads
"offline", and pressing one shows the ⚠ alert. They reconnect on their own
within a few seconds once the app is up.

Note that iaf / max share one accumulator, and response / time series share one
capture, so a Response and a Time Series Capture key light up together.

**Port:** default 47820. If you change it under **Settings → stream deck /
remote control** in the app, set the same port in any key's settings (it's
shared by all keys).

## Install from the app (easiest)

In PenPressureProfiler: **Settings → stream deck / remote control → Install
Stream Deck plugin**. The app ships the plugin next to its exe as
`com.thesevenpens.penpressureprofiler.streamDeckPlugin` and opens it; Stream
Deck installs it (or updates an older version) itself, without restarting.
The line next to the button shows "Not installed", "Installed (1.1.0)",
"Update available: …" or "Stream Deck not found". When the installed version
matches, the button is disabled: Stream Deck ignores a package whose version is
already installed, so **bump `Version` in `manifest.json` (and the csproj)
whenever the plugin changes**.

The package is built by `PenPressureProfiler/StreamDeckPlugin.targets` during
the app build (only when plugin files changed; skip with
`-p:BuildStreamDeckPlugin=false`) and is included in `dotnet publish` output.

## Build and install from source (development)

Needs only the .NET SDK (11). No Node.js.

```powershell
.\install.ps1
```

This publishes the plugin, quits Stream Deck, replaces
`%APPDATA%\Elgato\StreamDeck\Plugins\com.thesevenpens.penpressureprofiler.sdPlugin`
(nothing else is touched; your profiles stay as they are), and starts Stream
Deck again. `.\install.ps1 -BuildOnly` just builds into
`com.thesevenpens.penpressureprofiler.sdPlugin\bin\`.

The plugin is a native exe (`CodePathWin` in the manifest), published
self-contained, trimmed and single-file for win-x64 (about 12 MB). It runs
without a .NET runtime installed.

To uninstall: quit Stream Deck, delete that folder, start Stream Deck.

Logs: `%APPDATA%\Elgato\StreamDeck\logs\com.thesevenpens.penpressureprofiler0.log`
(command failures are logged there).

## Layout (reusing it for another app)

```
src/
  StreamDeck/StreamDeckConnection.cs   generic: Stream Deck SDK v2 WebSocket protocol for a native plugin
                                       (keys, and dials: dialRotate / dialDown / touchTap, setFeedback)
  AppLink/AppControlClient.cs          generic: client for the localhost control protocol, auto-reconnect
  Actions/PenPressureActions.cs        app-specific: action UUIDs, targets, key and dial rendering
  Actions/DialMath.cs                  app-specific, pure: dial turn → command, touch-strip text
                                       (compiled into PenPressureProfiler.Tests)
  Program.cs                           wiring
com.thesevenpens.penpressureprofiler.sdPlugin/
  manifest.json                        plugin + action definitions
  ui/inspector.html                    property inspector (plain HTML/JS, no build step)
  imgs/*.svg                           icons and key images
install.ps1                            build + install
```

For another app: copy this folder, rename the UUIDs (manifest, folder name,
`PenPressureActions`), and change `Actions/` and the inspector's drop-down to
that app's actions and targets. `StreamDeck/` and `AppLink/` stay as they are.
On the app side, see "Reusing it in another app" in the protocol doc.
