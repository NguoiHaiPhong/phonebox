# PC mouse on the phone

The Windows agent can send mouse input to the foreground PhoneBox Android app over its authenticated USB connection.
Move the pointer through the outside right edge of the Windows desktop to reach PhoneBox. Move back through
the left edge of PhoneBox to return. In the agent's tray menu, **PhoneBox mouse position** lets you put the panel
to the left of Windows or use the shortcut only. **Ctrl+Alt+F9** switches control in either direction.

Move the mouse to move the cursor shown on the phone. Left-click activates controls, holding the left button drags,
the wheel scrolls, and right-click performs PhoneBox's Back action. This controls PhoneBox's own WebView, including
custom HTML widgets. It requires neither root nor a system overlay permission.

Capture needs a foreground panel. Crossing the edge while holding a button in Windows or dragging inside PhoneBox
keeps the drag on its original display. Closing or backgrounding the panel, losing the USB stream, or stopping
the agent releases Windows mouse input. Only one panel can own the input stream at a time. A full input queue
releases capture instead of silently dropping button-up events.

## Development build

Run the normal agent build and Android lint checks described in DEVELOPMENT.md. For a separately installed Android
test app, use the Gradle tasks `lintMouse assembleMouse`. This builds the `net.oxog.phonebox.deskpanel.mouse` package
with the debug signing key and keeps the original app installed. Set `PHONEBOX_MOUSE_BUILD=1` in the Windows agent's
environment to select that test package. A normal build without this variable selects the original application.

The additional `GET /api/pc-mouse/stream` endpoint is allowed only on the authenticated USB tunnel. The native Android
activity reports its view size and receives a bounded JSON event stream,
draws its cursor in the app window, and dispatches touch and wheel events to the WebView. The Windows tray thread owns
the global hotkey and mouse hook. The local `/api/pc-mouse/status` endpoint reports connection and capture state, and
`POST /api/pc-mouse/release` provides local recovery.
