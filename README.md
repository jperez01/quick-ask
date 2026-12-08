# Quick Ask

A small Windows (ARM64) tray app: press Ctrl+Alt+Shift+Space, type a question, press Enter, and it opens
a new chat in the Claude or ChatGPT desktop app with your text, model and effort/power already set.

- Build: `.\build.ps1` (needs Visual Studio's Roslyn compiler; targets .NET Framework 4.8.1, ARM64).
- `QuickAsk.cs`: startup, settings lists (`Config`) and the code that drives the two apps through UI Automation.
- `Popup.cs`: the popup window (WPF), themes and the Ctrl+K model & effort panel.
- Settings: `%APPDATA%\QuickAsk\settings.txt`. Log (never contains your text): `%APPDATA%\QuickAsk\log.txt`.
- Test commands (no new chat, no typing): `--test-model claude|chatgpt "<model>"`, `--test-effort <level>`,
  `--test-power <level>`, `--test-settings chatgpt "<model>" "<power>"`.

When an app renames a menu entry or adds a model, update `Config` in `QuickAsk.cs`.
