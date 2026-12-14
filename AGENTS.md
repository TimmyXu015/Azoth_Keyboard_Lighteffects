# Notes for AI coding agents (Codex / GPT / Claude)

Read README.md first. This file is the working contract for changes.

## What runs where
- Everything runs on the owner's Windows PC under **Windows PowerShell 5.1**. C# is compiled at runtime with `Add-Type`
  (.NET Framework, **C# 5 only**: no `$"..."`, no `out var`, no tuples, no local functions, no `=>` members, no `nameof`).
- `azfx.ps1 -Design …` recompiles `AzHid.cs` + `AzFx.cs` into `AzLight.dll` when the sources are newer.
- You probably cannot reach the keyboard. Never claim a change "works on the keyboard" unless the owner tested it.
  Mono `mcs -langversion:5` is a good offline compile check for `AzFx.cs` (stub out `AzHid`, drop the UIAutomation toast class).

## Hard rules (hardware safety)
- **Never send `50 55`** (writes the keyboard's flash). The whole design relies on "unplug = back to factory settings".
- Don't invent new HID commands. Several unknown `24 xx` queries hang the control interface until the USB cable is replugged.
- Only one process may talk to the HID interface at a time during an OLED upload: uploads hold the global mutex
  `Global\AzothExOledUpload`, stop the animation worker, and restart it afterwards. Keep that pattern for anything new
  that talks to the screen.
- The animation worker is the only long-running HID writer. One-shot commands stop it first and restart it after.

## Files and encodings
- `.ps1` files that contain Chinese text must be saved as **UTF-8 with BOM** (PowerShell 5.1 reads BOM-less files as ANSI).
  `.gitattributes` keeps bytes as they are; don't normalise line endings or strip BOMs.
- `launch-tray.vbs` is UTF-16 LE.
- Runtime state (logs, `scene.state`, `last-design.txt`, `oled\`, `AzLight.dll`, …) is gitignored. Personal settings
  go in `local-config.json` (gitignored).

## Adding a lighting effect
1. Add a helper block + a `case "<name>":` in `AzFx.Render` (`AzFx.cs`). Use a unique name prefix for statics.
   `Render(effect, t, cols, outRgb, state)` is called per key with `t` in seconds; effects should be deterministic in `t`
   or use fixed-step state (see `balls` / `dragons`). `cols[0]` is the background by convention.
2. Add one or more `designs\*.json` with `family` / `skin` so the tray groups them. The tray renders the menu icon from
   the engine automatically.
3. Owner's taste, learned the hard way: motion below ~2.5 keys/s reads as frozen, above ~20 keys/s as flicker; no pauses;
   pure red is `#ff0000` (no pinkish/whitish reds); warm yellow `#ffb400` (pure yellow looks lime on these LEDs); full brightness.

## OLED animations
- 184×97, RGB565, ~16 KB/s upload (≈2.2 s per frame). Keep GIFs ≤ ~200 frames.
- Don't commit ASUS's official GIFs or derived variants of them; the repo stays free of ASUS assets.

## Working with the owner
- Communicate in Chinese. The owner judges on the real keyboard; render previews (GIFs) of new effects/variants so they can choose
  before anything is installed.
- Work on a branch and open a pull request; don't push straight to `main`.
