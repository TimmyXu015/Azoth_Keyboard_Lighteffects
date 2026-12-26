# Notes for AI coding agents (Codex / GPT / Claude)

Read README.md first. The safety, upload and shared-folder rules below are binding. The design parts are only directions.
Keep this file that way: facts, safety and broad preferences. Don't write the details of one effect into it as a rule.

## What runs where
- Everything runs on the owner's Windows PC under **Windows PowerShell 5.1**. C# is compiled at runtime with `Add-Type`
  (.NET Framework, **C# 5 only**: no `$"..."`, no `out var`, no tuples, no local functions, no `=>` members, no `nameof`).
- `azfx.ps1 -Design …` recompiles `AzHid.cs` + `AzFx.cs` into `AzLight.dll` when the sources are newer.
- Switching between animated designs does not restart anything: `Switch-Live` (`switch-lib.ps1`) hands the design to the running worker.
  After the engine sources change, the next `azfx.ps1 -Design …` rebuilds and restarts it.
- `tray.ps1` builds its menu once and only refreshes ticks when it opens. Keep slow work (reading files, drawing icons) out of
  `Refresh-Menu`. `tray.ps1 -SelfTest` prints the timings.
- You probably cannot reach the keyboard. Never claim a change "works on the keyboard" unless the owner tested it.
  Mono `mcs -langversion:5` is a good offline compile check for `AzFx.cs` (stub out `AzHid`, drop the UIAutomation toast class).

## Hard rules (hardware safety)
- **Never send `50 55`** (writes the keyboard's flash). The whole design relies on "unplug = back to factory settings".
- Don't invent new HID commands. Several unknown `24 xx` queries hang the control interface until the USB cable is replugged.
- Only one process may talk to the HID interface at a time during an OLED upload: uploads hold the global mutex
  `Global\AzothExOledUpload`, stop the animation worker, and restart it afterwards. Keep that pattern for anything new
  that talks to the screen.
- The animation worker is the only long-running HID writer. One-shot commands stop it first and restart it after.

## Screen uploads: hands off the keyboard (传屏幕时别动键盘)
Sending a GIF to the screen takes 2 to 8 minutes over the same slow channel as the lighting. Interrupting it ruins the upload.
- **Before you do anything on the owner's PC, run `powershell -ExecutionPolicy Bypass -File azfx.ps1 -Busy`.** It prints `BUSY` or
  `FREE` and touches nothing.
- While it says `BUSY`, do **not**: apply or stop a design, install or overwrite engine files (`AzFx.cs`, `AzHid.cs`,
  `azfx.ps1`, `tray.ps1`), rebuild `AzLight.dll`, restart the tray, send any HID command, or end a PowerShell process.
  Wait and ask again; don't work around it.
- Reading files, writing on your own branch outside that folder, and pushing to GitHub are fine at any time. They never reach
  the keyboard.
- `azfx.ps1` itself refuses every command during an upload (exit code 3). Don't remove that check, and don't open the keyboard's
  HID interface from your own script.

## Several agents share one folder
Claude, GPT/Codex and others all work for the same owner, sometimes at the same time, in the same `AzothLab` folder.
- Run `git status` and look at the branch first. Uncommitted changes you didn't make belong to someone who may still be working.
- Never replace a whole file that has someone else's uncommitted changes. Edit only your own block (each effect in `AzFx.cs` has
  its own prefix and header) and leave the rest byte for byte.
- Don't switch branches, stash, reset or clean while someone else's work is uncommitted.
- Commit your own work on your own branch as soon as it works, and say in the message which agent made it.
- No `.bak` copies in the project folder: git keeps the history. Put one-off files under `_archive\` or outside the folder.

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

## What the owner likes (directions, not specifications)
These say what to aim for. How to get there is yours: keys, colours, timing, shapes and structure are design decisions, and
nothing in the existing effects is a template you have to follow. If one of these really gets in the way of your idea, set it
aside for that effect and say so.
- **As bright as it gets.** The owner loves light pollution. Whatever should be the brightest part goes to full.
- **Keep some sense of place.** From Splatoon's maps: some landmarks can never be inked, so players don't get lost once
  everything is painted. An effect that floods the whole board gains from something that stays put. What that is, where it
  sits, which colour it has, and whether your effect needs it at all, is up to you.
- **Colour may give way to the point.** When one motion or idea has to hit hard, a smaller palette is fine.
- **A change of flavour is welcome** now and then; the same solution doesn't have to come back every time.

## Physical facts
- **Caps and case change.** What is on the keyboard now, and how light leaves it, is at the very top of `README.md`
  (「键盘当前状态」). Read it before you design; don't rely on what you remember. When the owner tells you about a hardware change,
  update that section and its date first.
- Every key has one LED under its switch, wide keys and the space bar too. With any caps, the space bar shows as a dot in the
  middle, not as a lit bar.
- The LEDs shift some colours: pure yellow looks lime, slightly pinkish reds look washed out. Very slow motion reads as
  frozen, very fast motion as flicker.
- The F row has gaps that `AzFx.X` ignores. `TX` holds the real key centres (call `TxSetup` once).

## Engine helpers (use them if they help)
- `AzFx.Boost` runs on every animated effect after `Render` and lifts mid tones to full; `"boost": false` in a design turns it off
  for that design.
- `AzFx.HitKey` / `HitSeq` tell which key was pressed (key index only, in memory). Never log or store key presses. Call
  `AzKeyRate.Level()` once per frame to keep the watcher running; it stays off in the tray's icon renderer.
- `TxLM` / `TxMark(k)` are the fixed keys that some existing effects share. They are not a standard: pick your own keys in your
  own block, or none, and leave the shared list as it is.

## OLED animations
- 184×97, RGB565, ~16 KB/s upload (≈2.2 s per frame). Keep GIFs ≤ ~200 frames.
- Don't commit ASUS's official GIFs or derived variants of them; the repo stays free of ASUS assets.

## Working with the owner
- Communicate in Chinese. The owner judges on the real keyboard; render previews (GIFs) of new effects/variants so they can choose
  before anything is installed.
- Work on a branch and open a pull request; don't push straight to `main`.
