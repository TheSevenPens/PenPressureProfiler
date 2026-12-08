# Remote control protocol (Stream Deck)

PenPressureProfiler runs a small control server on **localhost** so other
programs on the same PC, mainly the Stream Deck plugin in
[`streamdeck-plugin/`](../streamdeck-plugin/), can start/stop capture and clear
data. The protocol is generic: any app can host the same server and reuse the
same client code. Only the action and target names are app-specific.

## Server

- Listens on `127.0.0.1` and `[::1]` only, port **47820** by default.
- **Settings → stream deck / remote control** has an on/off switch (on by
  default), the port, and a status line ("Listening on localhost:47820", or
  why it couldn't start, e.g. port in use). Changes apply immediately and are
  saved in `%LOCALAPPDATA%\PenPressureProfiler\settings.json`
  (`remoteControlEnabled`, `remoteControlPort`).
- No admin rights needed: it uses a plain TCP listener, not http.sys.
- The same section has an **Install Stream Deck plugin** button (see
  [streamdeck-plugin/README.md](../streamdeck-plugin/README.md)).
- Requests whose `Host` isn't `localhost` / a loopback address, or which carry
  a non-localhost `Origin` header (that is, sent by a web page in a browser),
  are refused with 403. A website can't drive the app.

| Endpoint            | Method | What it does |
|---------------------|--------|--------------|
| `/ws`               | GET    | WebSocket. Pushes `hello` + `state` on connect, then `state` on every change; accepts `command` and `getState`. |
| `/api`              | GET    | The `hello` message. |
| `/api/state`        | GET    | The current `state` message. |
| `/api/command`      | POST   | Body = a `command` message. Replies with a `result`: HTTP 200 if `ok`, 409 if the command failed, 400 if the message was malformed. |

All messages are single JSON objects (UTF-8, one per WebSocket text frame).

## Client → server

```json
{"type": "command", "id": "17", "action": "capture.toggle", "target": "iaf"}
{"type": "getState", "id": "18"}
```

- `type` is optional and defaults to `"command"` (handy for `curl`).
- `id` is optional (string or number) and is echoed in the `result`.
- `steps` is optional: a whole number from 1 to 100 (default 1). It asks for
  the action that many times **as one change** (one redraw, one `state`), e.g.
  a Stream Deck + dial turned 3 notches sends
  `{"action": "range.center.increase", "steps": 3}`. Only the actions marked
  below take it; `steps` > 1 on any other action fails with `ok: false`. A
  bad value (0, 2.5, a string) is a malformed message. Apps from before
  `steps` existed ignore it and do one step.
- `source` is optional: a string qualifier for the actions that take one
  (`readings.record`: `"scale"` or `"crossing"`). Sent to any other action it
  fails with `ok: false`; a non-string is a malformed message.

## Server → client

```json
{"type": "hello", "protocol": 1, "app": "PenPressureProfiler", "version": "1.29.0",
 "actions": ["capture.toggle", "capture.start", "capture.stop", "clear", "page.show",
             "range.center.increase", "range.center.decrease", "range.width.increase",
             "range.width.decrease", "bucket.increase", "bucket.decrease", "overview.cycle",
             "page.next", "page.previous", "range.center.toReading",
             "readings.record", "readings.newCard", "readings.driftCorrect", "readings.undo"],
 "targets": ["iaf", "max", "response", "timeseries"]}

{"type": "result", "id": "17", "ok": true}
{"type": "result", "id": "20", "ok": true, "data": {"value": 7.46, "kind": "iaf", "source": "crossing", "card": 3}}
{"type": "result", "id": "19", "ok": false, "error": "Unknown target \"foo\". Expected one of: iaf, max, response, timeseries."}

{"type": "state", "page": "iaf",
 "capturing": {"iaf": true, "max": false, "response": false, "timeseries": false},
 "accumulator": {"iaf": {"center": 5, "width": 10, "min": 0, "max": 10, "bucket": 0.5,
                         "limits": {"centerMin": 0, "centerMax": 30, "widthMin": 1, "widthMax": 30,
                                    "buckets": [0.1, 0.2, 0.25, 0.5, 1]}},
                 "max": {"center": 250, "width": 500, "min": 0, "max": 500, "bucket": 25,
                         "limits": {"centerMin": 0, "centerMax": 1000, "widthMin": 50, "widthMax": 1000,
                                    "buckets": [5, 10, 25, 50, 100, 200]}}},
 "overview": "zoom", "minCount": 10, "scale": "live"}
```

- `hello` is sent once per WebSocket connection. `protocol` changes only for
  incompatible changes.
- `result` answers every command (or a malformed message, with `ok: false`).
  Some actions add a `data` object (app-defined), e.g. what `readings.record`
  stored. Clients that don't know it ignore it.
- `state` is sent on connect, after `getState`, and whenever it changes (from
  any source: mouse, keyboard shortcut or remote). Identical states aren't
  repeated. Apart from `type`, its fields are app-defined.

## PenPressureProfiler actions and targets

| action           | effect |
|------------------|--------|
| `capture.toggle` | Start capture on the target page if it isn't capturing there, otherwise stop it. |
| `capture.start`  | Start capture (no-op if already capturing there). |
| `capture.stop`   | Stop capture (no-op if not capturing). |
| `clear`          | The page's Clear: accumulator buckets on iaf / max, all captures on response / time series. **`target` is optional**: omit it (or send `"current"`) to clear whichever capture page is showing, like the Delete key, without switching pages; on any other page (scale, tablet, about, settings) it fails with `ok: false`. With an explicit target it switches to that page first. |
| `page.show`      | Just switch to the target page (shows the analysis area if another page such as settings is open). |
| `range.center.increase` / `range.center.decrease` | iaf / max only. **`target` is optional here**: omit it (or send `"current"`) to act on whichever of iaf / max is showing, without switching pages; if neither is showing the command fails (`ok: false`). With an explicit target it switches to that page first, like other commands. Move the accumulator range's center one step (0.5 gf on iaf, 25 gf on max; limits 0–30 / 0–1000 gf), like the Center spinner's arrows. **Keeps the data**: the samples already counted re-sort into the new range, as in the app. |
| `range.center.toReading` | iaf / max only; `target` optional, as for center. Set the center to the scale's current reading (the live "physical" value), clamped to the center limits and rounded to 0.01 gf (what the Center spinner shows; not snapped to the step, like a typed value). **Only while the scale is live** (`state.scale` is `"live"`: reading, no error, a reading in the last second, the green dot in the app); otherwise `ok: false` ("The scale isn't reading." / "…no data is arriving."). **Keeps the data.** No `steps`. The Stream Deck Center Dial sends it on push. |
| `range.width.increase` / `range.width.decrease` | Same for the width (1 gf on iaf, 50 gf on max; limits 1–30 / 50–1000 gf). **Keeps the data.** |
| `bucket.increase` / `bucket.decrease` | iaf / max only; `target` optional, as for center. Select the next larger / smaller bucket size in the picker (iaf 0.1, 0.2, 0.25, 0.5, 1 gf; max 5, 10, 25, 50, 100, 200 gf). **Keeps the data.** |
| `readings.record` | iaf / max only; `target` optional, as for center. Records into the current **reading card** (IAF on iaf, Max on max), exactly like Enter / Shift+Enter in the app; a card is created if there are none. **`source`**: `"scale"` (default) = the live scale reading, **only while the scale is live**; `"crossing"` = the range overview's 50% crossing, exactly as the chart shows it (same counts and Min count filter), **only when it shows one** (the scale needn't be live). Rounded to 0.01 gf (IAF) / 0.1 gf (Max). Never overwrites: if the card already has that value, `ok: false` ("IAF already recorded on this card — press N for a new card."). Other refusals: "Scale not live — not recorded.", "No crossing value right now — not recorded.". On success `data` = `{"value", "kind": "iaf" \| "max", "source", "card"}` (card number). Saved immediately. No `steps`. The Stream Deck **Record Scale Reading** / **Record Crossing Value** keys send it. |
| `readings.newCard` / `readings.driftCorrect` / `readings.undo` | iaf / max only; `target` optional, as for center. The READINGS pane's N, T and Ctrl+Z: a new empty current card (`data` = `{"card"}`, its number; the Stream Deck **New Reading Card** key sends it); subtract the live scale reading from the most recently recorded value (once per value, scale must be live; `data` = `{"value", "raw", "offset", "kind", "card"}`: the corrected value, the value as recorded, the subtracted reading; the Stream Deck **Drift Correct** key sends it); undo the last correction / value / new card / duplicate / delete / erase. `ok: false` with the app's note when refused (e.g. "Already drift-corrected.", "Nothing to undo."). No `steps`, no `source`. |
| `page.next` / `page.previous` | Takes **no target** (or `"current"`) and **takes `steps`**. Switch to the next / previous main navigation tab from the one showing, in the app's order and wrapping: iaf → max → response → timeseries → scale → tablet → iaf. About and settings aren't in the cycle; from them (they come after tablet in the app) `page.next` goes to iaf and `page.previous` to tablet. Unlike `page.show` (capture pages only), this reaches scale and tablet. Leaving iaf / max stops the accumulator, as with `page.show`. A full turn (`steps` 6) stays put. |
| `overview.cycle` | iaf / max only; `target` optional, as for center. Show the next range overview chart tab: Zoom strip → Curve → Minimap → Zoom strip, exactly like clicking the tab (saved as `rangeOverviewTab` in settings.json). One setting shared by both pages. Data is untouched. |

Targets: `iaf`, `max`, `response`, `timeseries`. **Every command targets a
page** (`clear` and the iaf / max-only commands may instead act on the visible
page, and `page.next` / `page.previous` move from it, see above). If that page isn't showing, the app switches to it first, then acts,
exactly like pressing the page's button (or the Space / Delete shortcuts). A
disabled button gives `ok: false`.

`state.page` is the visible page: one of the targets, or `scale`, `tablet`,
`about`, `settings`. So `state.page` equals a target only while that capture
page is really showing; a "page" key comparing the two never lights on the
other pages.

`state.accumulator` has each accumulator page's range and bucket size in gf
(iaf and max each keep their own): `center` and `width` as set, and the
resulting `min` / `max` for information. min = center − width/2 and max =
center + width/2, except that min is cut off at 0 gf (center 2, width 10 → 0…7):
the center stays where it was put. A setting command at a limit returns
`ok: false` with the reason, and nothing changes. (Protocol clients from before
this change used `range.min.*` / `range.max.*`; those are gone and now return
"Unknown action".)

The `range.center.increase/decrease`, `range.width.*` and `bucket.*` actions **take `steps`**:
`steps` 3 is three spinner steps (or three places in the bucket picker) set as
one value. It stops at the limit, so it only fails (`ok: false`) when the
setting is already there.

Each `state.accumulator` entry also has `limits`: what the center / width
spinners allow and the bucket sizes in the picker (smallest first), so a client
can show where a value sits (the Stream Deck + touch-strip bar).

`state.overview` is the range overview chart tab shown on the iaf / max pages:
`"zoom"`, `"curve"` or `"minimap"`. It changes on `overview.cycle` and when the
tab is clicked in the app.

`state.minCount` is the iaf / max charts' **Min count** filter (0–20): counts
below it are hidden in the range overview (the table shows every count). Read
only; set it with the ribbon slider.

`state.scale` is the scale connection, as the dot next to "scale" in the app's
navigation shows it: `"live"` (reading and data arriving), `"nodata"` (reading
started, nothing arriving for over a second) or `"off"` (not reading, no COM
port, or an error). It changes as the dot does.

### How `capturing` maps to the app

Capture isn't independent per page, and `capturing` reflects that:

- **iaf / max** share the accumulator. It accumulates into whichever of the two
  is showing, and leaving both pages stops it. So at most one of `iaf` / `max`
  is true. Toggling `iaf` while `max` is accumulating switches to iaf and
  leaves it capturing there (the command reads "was iaf capturing?" before it
  navigates).
- **response / time series** share one stability capture, so `response` and
  `timeseries` are always equal. It keeps running if you switch to iaf / max.

## Trying it

```powershell
Invoke-RestMethod http://localhost:47820/api/state
Invoke-RestMethod -Method Post http://localhost:47820/api/command -ContentType application/json -Body '{"action":"capture.toggle","target":"iaf"}'
```

## Reusing it in another app

Copy `PenPressureProfiler/RemoteControl/ControlProtocol.cs`,
`IControlHandler.cs` and `ControlServer.cs` (no app dependencies; change the
namespace), implement `IControlHandler` (see `CaptureControlHandler.cs` for an
example that marshals onto the UI thread), and start a `ControlServer`. On the
Stream Deck side, `streamdeck-plugin/src/StreamDeck/` and
`streamdeck-plugin/src/AppLink/` are reusable as they are; only
`src/Actions/` is app-specific.
