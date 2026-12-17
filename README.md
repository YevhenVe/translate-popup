# Translate Popup

Small Windows 11 tray app: select text anywhere, press **Ctrl+C twice**, and a Google Translate
popup appears next to the pointer. Acrylic card with 16 px corners, follows light/dark mode.

- Google detects the language of the copied text; the tray menu → **Translate into** says what each one goes to.
  Defaults: English → Russian, Spanish → Russian, Russian → English, Ukrainian → English, any other → Russian.
- The popup header reads `English (detected) → RU ⌄`: click the target to translate the same text into
  RU / UA / SP / EN instead (this popup only).
- Long translations stop at 640 px high and scroll, with a thin Windows 11-style scrollbar.
- **Enter** while the popup is open replaces the copied text with the result. The copy button puts it on the clipboard.
- Close the popup with **Esc** or its × button.
- Text typed in the wrong keyboard layout is fixed instead of translated, word by word: `ghbdtn` → `привет`,
  `руддщ vbh` → `hello мир`. Tray menu → **Fix wrong keyboard layout** switches it off.
- Optional translation by meaning with Groq: tray menu → **Groq** → **Enter API key…** (free key from
  console.groq.com/keys). Google's translation shows first, Groq's replaces it; the header says which one you see.
- **Translate | Check** tabs in the popup header (**Tab** switches right after the double Ctrl+C): Check has Groq
  fix and smooth out English text, with short notes on what changed; Enter pastes it back. Needs the Groq key.
- "Start with Windows" in the tray menu: off, Run key, Startup folder shortcut or Task Scheduler (per user, no admin).
- Settings: `%AppData%\TranslatePopup\settings.json`.

Translation uses Google's free endpoints that browser extensions use (`client=dict-chrome-ex`, then `client=gtx`):
no key, unofficial, rate-limited per IP — when one is limited the other is tried. With a Groq key the copied text
also goes to Groq. The key is kept as plain text in `settings.json`.

## Build

```
publish.cmd          → dist\TranslatePopup.exe   (needs .NET 10 Desktop Runtime)
```

Dev helpers: `tools\demo.ps1` (runs `--demo` and screenshots the popup), `TranslatePopup.exe --write-ico <path>` (regenerates `app.ico`).

## How the acrylic works

DWM rounds windows by 8 px at most, so the popup is two windows at the same spot:
a surface-less window (`WS_EX_NOREDIRECTIONBITMAP`) whose only content is Windows.UI.Composition visuals
(system host backdrop brush + tint, clipped to an anti-aliased 16 px rounded rectangle, plus shadow and border),
and a transparent WPF window with the text, owned by the first so it always stays above it.
Neither window ever takes focus.
