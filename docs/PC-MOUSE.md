# PC mouse on the phone

The Windows agent can send mouse input to the foreground PhoneBox Android app over its authenticated USB connection.
By default, moving the pointer past the outer right edge of the Windows desktop moves it onto PhoneBox, and moving
back past PhoneBox's left edge returns it to Windows. **Ctrl+Alt+F9** toggles control in either direction (if another
program already holds that global hotkey, edge/corner transfers and the tray menu still work).

## Trigger positions, edge ranges, and corners

Configure the trigger in the tray menu (**PhoneBox mouse position**) or in **Settings › Device › PC mouse**
(`pcMouse` in `config.json`, applied immediately without restarting):

- **Off** (`"off"`): disables mouse sharing and removes the Windows mouse hook and hotkey.
- **Shortcut only** (`"shortcut"`): switches only via **Ctrl+Alt+F9** or the tray menu.
- **4 desktop edges** (`"left"`, `"right"`, `"top"`, `"bottom"`): crosses on the chosen outer edge of a monitor,
  optionally restricted to a percentage segment (`rangeStart`–`rangeEnd`, default `0`–`100`, minimum span `5%`).
  For example, `"right"` with `60`–`100` activates only in the lower-right section of the right edge; `"bottom"`
  with `70`–`100` activates only in the bottom-right strip. Moving back across the opposite PhoneBox edge returns
  the cursor to Windows at the matching position along that segment.
- **4 screen corners** (`"top-left"`, `"top-right"`, `"bottom-left"`, `"bottom-right"`): crosses only when the
  pointer enters the chosen outer corner within `cornerSize` pixels along both outer edges (default `96`, range
  `16`–`400` px). The pointer enters near the matching corner of PhoneBox and returns to Windows when moved back
  across the left edge (for right corners) or right edge (for left corners), placed inside Windows outside the
  trigger zone.

## Controls & safety

Move the mouse to move the DPI-scaled cursor shown on the phone. Left-click activates controls, holding the left
button drags, the wheel scrolls, and right-click performs PhoneBox's Back action. This controls PhoneBox's own
WebView, including custom HTML widgets, and requires neither root nor a system overlay permission.

Capture needs a foreground panel. Crossing an edge or corner while holding a mouse button in Windows, or dragging
inside PhoneBox, keeps the drag on its original display. Closing or backgrounding the panel, losing the USB stream,
or stopping the agent releases Windows mouse input immediately (the stream exits on host shutdown). Only one panel
can own the input stream at a time. A full input queue releases capture instead of silently dropping button-up events.

## Development build

Run the normal agent build and Android lint checks described in DEVELOPMENT.md. For a separately installed Android
test app, use the Gradle tasks `lintMouse assembleMouse`. This builds the `net.oxog.phonebox.deskpanel.mouse` package
with the debug signing key and keeps the original app installed. Set `PHONEBOX_MOUSE_BUILD=1` in the Windows agent's
environment to select that test package. A normal build without this variable selects the original application.

The additional `GET /api/pc-mouse/stream` endpoint is allowed only on the authenticated USB tunnel. The native Android
activity reports its view size and receives a bounded JSON event stream, draws its cursor in the app window, and
dispatches touch and wheel events to the WebView. The Windows tray thread owns the global hotkey and mouse hook.
The local `/api/pc-mouse/status` endpoint reports connection, capture, hook, hotkey, and trigger settings, and
`POST /api/pc-mouse/release` provides local recovery.
