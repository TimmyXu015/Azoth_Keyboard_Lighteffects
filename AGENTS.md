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

## Owner's preferences (stated by the owner; follow them by default)
- **Maximum light, always.** The owner loves light pollution and does not want to toggle anything: the daylight boost stays on
  everywhere, and whatever is meant to be the brightest part goes to full level. Don't tone effects down "for comfort" and
  don't add brightness switches.
- **The space bar is weak.** Its only light point is at the switch, the rest of the bar does not glow.
- **Keep landmarks (the Splatoon map rule).** Some landmarks and cover can never be inked, so players don't lose their sense of
  direction once everything is painted. Apply the same idea to any effect that floods the board: a few fixed keys or lines
  keep their colour, and they should act as part of the effect (walls that block ink, keys a blade cannot cut), not as a
  sticker on top. The set is F, J, Esc, Enter and the whole function edge on the right: Ins, Del, PgUp, PgDn and the four
  arrows. Their colour does not have to be neutral or independent of the rest every time: case gold and white are the
  classic choices, another colour now and then is welcome for variety.
- **Colour may give way to the point.** When an effect is about one strong motion or idea, cut the palette down, to one colour and
  black if that is what makes it hit. Example: 一闪 (slash) is one full colour, a black cut and a one-key white edge; its first
  version had four colours and the cut got lost. An effect like that needs no landmark keys. If you find that this rule really
  gets in the way of your design, ignore it for the time being.
- Leave the look of the 日蚀潮汐 (eclipse-tide) family as GPT designed it: `"boost": false`.

## Physical facts to design for
- Black PBT caps in a gold case: light only leaves through the legends and the gaps. Use big solid colour areas, separate them
  by hue rather than by brightness; thin bright lines and dim grounds disappear.
- The space bar has a single LED under its switch: a weak dot, not a bar. Never let it carry the picture.
- The F row has gaps. `AzFx.X` ignores them; new effects should use `TX` (call `TxSetup` once).
- Every animated effect goes through `AzFx.Boost` (always on) unless the design says `"boost": false`.
- Landmarks: use `TxLM` / `TxMark(k)` (12 keys, see the preferences above; call `TxSetup` first) and keep them steady when an
  effect floods the board. The list is shared by several effects, so check all of them if you change it.
- Key hits: `AzFx.HitKey` / `HitSeq` (key index only, in memory). Never log or store them. Call `AzKeyRate.Level()` once per
  frame to keep the watcher running; it stays off in the tray's icon renderer.

## OLED animations
- 184×97, RGB565, ~16 KB/s upload (≈2.2 s per frame). Keep GIFs ≤ ~200 frames.
- Don't commit ASUS's official GIFs or derived variants of them; the repo stays free of ASUS assets.

## Working with the owner
- Communicate in Chinese. The owner judges on the real keyboard; render previews (GIFs) of new effects/variants so they can choose
  before anything is installed.
- Work on a branch and open a pull request; don't push straight to `main`.
