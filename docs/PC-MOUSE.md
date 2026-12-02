# PC mouse on the phone

The Windows agent can send mouse input to the foreground PhoneBox Android app over its authenticated USB connection.
Press **Ctrl+Alt+F9** to switch control between Windows and PhoneBox. The same shortcut returns control to Windows.
The tray menu also has **Return mouse to Windows**.

Move the mouse to move the cursor shown on the phone. Left-click activates controls, holding the left button drags,
the wheel scrolls, and right-click performs PhoneBox's Back action. This controls PhoneBox's own WebView, including
custom HTML widgets. It requires neither root nor a system overlay permission.

Capture starts only after the shortcut is pressed and a foreground panel has connected. Closing or backgrounding the
panel, losing the USB stream, or stopping the agent releases Windows mouse input. Only one panel can own the input
stream at a time. A full input queue releases capture instead of dropping button-release messages.

## Development build

Run the normal agent build and Android lint checks described in DEVELOPMENT.md. For a separately installed Android
test app, use the Gradle tasks `lintMouse assembleMouse`. This builds the `net.oxog.phonebox.deskpanel.mouse` package
with the debug signing key and keeps the original app installed. Set `PHONEBOX_MOUSE_BUILD=1` in the Windows agent's
environment to select that test package. A normal build without this variable selects the original application.

The additional `GET /api/pc-mouse/stream` endpoint is allowed only on the authenticated USB tunnel and the existing
local agent port. It is excluded from Wi-Fi access. The native Android activity receives a bounded JSON event stream,
draws its cursor in the app window, and dispatches touch and wheel events to the WebView. The Windows tray thread owns
the global hotkey and mouse hook. The local `/api/pc-mouse/status` endpoint reports connection and capture state, and
`POST /api/pc-mouse/release` provides local recovery.
