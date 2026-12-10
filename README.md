# Universal Quick Replies — Windows Desktop Edition (v0.1.8 prototype)

A small floating toolbar for the **ChatGPT** and **Claude** Windows desktop apps. Each quick reply has:

- **One click (default)** – each reply button inserts the message and sends it. Tray → "One click inserts AND sends" turns this off, which gives back a main insert button plus a separate ➤ send arrow.
- **➤ arrow** – inserts the message and sends it.

It is a separate program. It does not modify ChatGPT, Claude, or the browser Tampermonkey script.

## Run it
1. Unzip anywhere (e.g. `D:\Claude\UniversalQuickReplies`).
2. Double-click `UniversalQuickReplies.exe`. A blue "Q" icon appears in the tray; there is no main window.
3. Switch to ChatGPT or Claude. The toolbar appears (bottom-centre of the window the first time) and hides when you switch away.

Tray menu: hide/show toolbar (also **Ctrl+Alt+Q** anywhere), **Launch at Windows startup** (per-user, no admin), reset position, **Manage replies**, **Diagnostics**, open settings folder / log, Exit.
The toolbar itself has ⚙ (manage), – (collapse to a small 💬 button) and a ⋮⋮ grip (drag to move).

## How it works (and what it will refuse to do)
- The toolbar is a *no-activate* window (`WS_EX_NOACTIVATE`, `WM_MOUSEACTIVATE → MA_NOACTIVATE`), so clicking it leaves keyboard focus in the chat app.
- Insert = save clipboard → put text on clipboard (excluded from Win+V history) → verify the target app is still the foreground window → Ctrl+V → read the text back via UI Automation when possible → restore your clipboard.
- The composer is the UI Automation **Edit** control that has focus in the same app. If none is focused, the app tries to focus the lowest Edit control in that window.
- If the box already contains exactly the reply you click ➤ on, Send skips the paste and just presses Enter.
- **Send refuses (and presses nothing) when:** the app isn't the foreground window; the composer can't be identified; the composer holds *different* text (setting `allowSendWithExistingDraft`); the pasted text can't be seen in the composer (when readable); focus moved before Enter. If the composer was found by the fallback, or `requireTextVerificationForSend` is on, an unreadable composer also blocks Send.
- Status messages appear under the toolbar. "Sent." is only shown when the text disappeared from the composer; otherwise it says it couldn't confirm.
- Only one action runs at a time (no double inserts).

## Settings — `%AppData%\UniversalQuickReplies\quick-replies.json`
```json
{
  "schemaVersion": 2,
  "replies": [ { "id": "…", "label": "Keep working", "text": "Keep working", "icon": "▶", "enabled": true } ],
  "targets": [
    { "id": "chatgpt", "displayName": "ChatGPT", "processNames": ["ChatGPT", "ChatGPT Classic"], "enabled": true },
    { "id": "claude",  "displayName": "Claude",  "processNames": ["claude"],  "enabled": true }
  ],
  "toolbar": { "left": 100.0, "top": 900.0, "collapsed": false },
  "behavior": {
    "allowSendWithExistingDraft": false,
    "requireTextVerificationForSend": false,
    "autoFocusComposer": true,
    "clickSends": true,
    "hotkeyEnabled": true,
    "startCollapsed": true,
    "launchAtStartup": true,
    "clipboardRestoreDelayMs": 350
  }
}
```
- Versioned: older files are migrated on load. A file from a *newer* version is never overwritten. A corrupt file is copied to `quick-replies.json.corrupt-<time>` and defaults are used.
- Import (Manager → Import…) accepts this format, `{"replies":[…]}`, or a bare array of strings/objects. Export writes the same format.
- To support another app (e.g. Locally Uncensored) add an entry to `targets` with its process name; use **Diagnostics** to find it.
- The browser userscript's storage is not read or changed.

## Several windows / monitors
Every visible ChatGPT or Claude window gets **its own toolbar**, attached to that window and following it when you move or resize it. While either app is the active window, both toolbars are shown (each over its own window); when you switch to some other program they all hide. Click a toolbar on a window that is *not* in front and the app brings that window forward first, then inserts/sends. Where you drag a toolbar is remembered relative to its window (per app, across restarts). Tray → "Reset toolbar position" restores the default spot. Collapsed/expanded is shared by all toolbars.

## Known limits (please read)
- **Process names are unverified.** `ChatGPT Classic` (verified) and `claude` are the process names. Run tray → **Diagnostics**, click in the composer within 5 s, and check "Matched profile". If it says NONE, put the reported process name into `targets`.
- Electron/WebView apps only expose their text boxes to UI Automation once accessibility is active. If Diagnostics shows the focused element is not `ControlType.Edit`, insertion/sending will be refused rather than guessed.
- A non-elevated program can't send keystrokes to an app running as administrator.
- Clipboard restore is best effort: formats that the source app renders on demand may not survive. If you copy something else during the ~0.4 s window, your newer copy is left alone.
- Windows only. Single instance.

## Build
Requires the .NET 8 SDK (Windows or Linux with `EnableWindowsTargeting`).
```
dotnet test tests/UniversalQuickReplies.Core.Tests
dotnet publish src/UniversalQuickReplies -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```
Layout: `Core` (settings, migration, matching — unit tested), `UniversalQuickReplies` (WPF, Win32, UI Automation), `tests`.
Update-readiness: version is in the csproj / `AppController.Version`; settings are schema-versioned; no installer state.

## Changelog (recent)
- 0.1.11: toolbar z-order follows its own app window, so other windows (e.g. File Explorer) cover it instead of it floating over everything.
- 0.1.10: docks directly above the message box by default (UI Automation finds the box); tray menu picks above-composer / title bar / free-floating.
- 0.1.9: title-bar docking; speed fixes (no drop shadow, separate follow timer, throttled window scan).

Release binaries (setup.exe, zip) are not stored in git; build with the commands above, or `makensis installer/installer.nsi` after copying the published exe next to it.
