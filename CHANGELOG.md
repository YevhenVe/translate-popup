# Changelog

## 0.5.0 — 2026-12-17

### Added
- **Translate | Check** tabs in the popup header. Check sends English text to Groq, which fixes grammar,
  spelling and articles and smooths out unnatural phrasing, keeping the meaning and tone; a few notes in
  Russian under the text say what changed and why. Enter pastes the checked text over the selection, as with
  a translation. Tab switches the tabs right after the double Ctrl+C (or in the popup once it has focus).
  Needs a Groq key; English only for now.

## 0.4.2 — 2026-12-12

### Changed
- The keyboard layout fix works word by word when a text mixes layouts: "руддщ vbh" becomes "hello мир".
  Words that are fine stay as they are ("hello vbh" → "hello мир").

## 0.4.1 — 2026-12-08

### Added
- Translation by meaning with Groq, using your own free API key. Tray menu → Groq → Enter API key… opens a
  window with a link to console.groq.com/keys; the key is checked with Groq before it is saved. Google's
  translation still shows at once (header "Google · waiting for Groq…"); Groq's replaces it when it comes
  (about a second) and the header then just says "Groq". Groq keeps tense and jargon (redline, MOP, FWA…) where Google breaks the meaning.
  If Groq is busy or fails, Google's translation stays with the reason in the header, and each failed
  attempt is noted in %APPDATA%\TranslatePopup\groq.log; if Google fails, Groq's is shown instead.

## 0.2.3 — 2026-12-06

### Changed
- The popup stays open when you click elsewhere; it closes with Esc or the new × button in its header.
- Enter replaces the copied text only until you click elsewhere or type something else: after that the
  selection it was made from may be gone, and Enter goes to the app as usual.

## 0.2.2 — 2026-12-06

### Fixed
- Text with a word Google filters (a slur, say) came back untranslated: Google returns the whole text as it was.
  Such text is now translated in pieces, so everything around that word is translated.
- A translation of two or three lines opened the popup at its full height with a scrollbar. The hidden text
  box kept the size of an earlier, narrower layout ("Translating…") and stretched the card; now only the
  measuring copy of the text sizes the popup.

## 0.2.1 — 2026-12-04

### Added
- **Enter replaces the text.** While the popup shows a translation (or fixed layout), a plain Enter pastes it
  over the text that was copied, in the app it came from; the popup closes. The result stays on the clipboard.
  Enter goes to the app as usual while the popup is translating, shows an error, or has been clicked into.

## 0.2.0 — 2026-12-04

### Added
- **Wrong keyboard layout fix.** Text typed with the wrong layout on ("ghbdtn" → "привет", "руддщ" → "hello")
  now shows up fixed in the popup on the same double Ctrl+C, instead of being sent to Google. The keys are read
  back through the layouts installed in Windows, and the Windows spell checker decides which reading is real
  words, so normal text is still translated as before. The copy button copies the fixed text; the language
  menu translates it. A comma or full stop at the end of a word stays as typed ("ghbdtn," → "привет,").
- Tray menu: **Fix wrong keyboard layout** to turn it off (on by default).

## 0.1.3 — 2026-11-30

### Fixed
- A dark 1 px line inside the card's right (and bottom) edge that grew with the shadow slider. Measuring the
  text to size the popup left WPF laying its card out 2 px narrower than the acrylic card, so the shadow's
  cut-out missed the acrylic's last pixels. The content is now laid out at the window's size after every measure.
- The shadow starts a little further inside the card, so it fades in smoothly at the card's edge instead of
  ending in a hard dark line.

## 0.1.2 — 2026-11-30

### Fixed
- A thin dark outline along the card's rounded corners (from 0.1.1's new shadow): the rectangle casting the
  shadow matched the card exactly, and the anti-aliased cut-out let a fringe of it show. It now sits 2 px inside.

## 0.1.1 — 2026-11-30

### Fixed
- Dark triangles flashing in the card's corners, still or while dragging. Windows now and then drew the
  acrylic blur as a square, ignoring its rounded clip; the acrylic window is now cut to the card's shape
  with a window region, which nothing can draw past. The shadow moved to the text window to stay whole.
- Both popup windows (acrylic and text) now move and resize in one step, so they can't drift a frame apart
  while dragging.

### Changed
- The popup fades in without the small upward slide (the rounded region stays in place).
- The tray icon's tooltip shows the version.

## 0.1.0 — 2026-11-29

First release.

- Ctrl+C twice translates the selected text in a Windows 11 acrylic popup next to the pointer.
- Detects the source language; per-language default targets in the tray menu (English and Spanish → Russian,
  Russian and Ukrainian → English, others → Russian) and a target menu in the popup header (RU / UA / SP / EN).
- Two free Google endpoints with fallback when one is rate-limited.
- Selectable, copyable text; draggable popup; 640 px max height with a Windows 11-style scrollbar.
- Appearance sliders with live preview: background transparency, shadow opacity, font size.
- Start with Windows via Run key, Startup folder shortcut or Task Scheduler; About box.
