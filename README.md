# Crimson Eye Seal

An evil eye made of ASCII, drawn live as a Windows desktop wallpaper.

![Crimson Eye Seal live on a 1920×1080 desktop](preview.png)

Pitch black, heavy, and always watching. A native C# renderer composites every
frame in software and pins it to the desktop behind your windows — no browser,
no runtime, about 10 ms a frame at 1080p.

## The native wallpaper

Runs as `CrimsonEyeWallpaper-Native/CrimsonEyeNative.exe` (or its shortcut
maker). It lives on the desktop and nowhere else: a layered, click-through,
focus-less window pinned directly in front of the desktop, so it shows up on
Win+D and at startup, and every app window draws over it. It never steals
clicks.

What's in it:

- **The seal** — rings of runes, a pentagram of line glyphs, five medallions, a
  guilloche braid, chevrons, a dashed ring, compass hands and a second script
  band, all drawn live so the tremor and pulses move the geometry itself.
- **The eye** — a lid-and-iris eye built from geometry: dark bloodshot sclera,
  torn slit pupil, wet lower rim, veins, iris ray fan. It blinks, glares, looks
  at your cursor while you are on the desktop, and snaps its pupil when you dart
  the pointer.
- **The page** — a full frame of faint typed glyphs, a dark red nebula, slow
  resonance waves, drifting wisps and a falling star.
- **Weather** — ash, embers, smoke, blood pool, tears, cracks, whispers,
  watchers that wake from shut slits, and ward bleed dripping off the outer rim.
- **The garden** — up to sixteen roses opening over the first few minutes,
  a thorned briar that winds around the ward, and loose petals that keep
  falling.
- **The dark sleep** — every minute or so the lid closes, the frame dims, a
  hush word appears, and the seal snaps awake with a pulse.
- **Hot states** — charging, pulsing and lock-on surge the circle white-hot
  and lift the frame rate.

### Run

Double-click `CrimsonEyeWallpaper-Native/CrimsonEyeNative.exe`. A red eye
appears in the tray. "Start with Windows" is on by default.

| Input | Effect |
|---|---|
| `Ctrl+Alt+E` | stop / resume following the cursor |
| Tray menu | Follow the cursor, Blink now, Pulse now, Pause animation, Start with Windows, Exit |

The full guide is in [`engine/README-NATIVE.txt`](engine/README-NATIVE.txt)
(also copied into the build folder).

> Desktop icons paint over a desktop-level window: keep "Show desktop icons"
> off while the seal is on.

### Build

The engine is plain C# 5 compiled by the .NET Framework `csc.exe` that ships
with Windows. Nothing to install.

```powershell
powershell -ExecutionPolicy Bypass -File engine\build-native.ps1
```

The exe must not be running while building (`csc` cannot overwrite a loaded
file).

### Sources

| File | Role |
|---|---|
| `engine/native/Canvas.cs` | software compositor — blits, tinted glyphs, rotated text, soft dots, radial glow, direct-to-DIB surface |
| `engine/native/Seal.cs` | palette, glyph atlas, layout, backdrop/field baking, the seal, timing and state |
| `engine/native/SealEye.cs` | the eye, watchers, whispers, arc text, dust, drips |
| `engine/native/SealRoses.cs` | roses, petals and the briar |
| `engine/native/NativeHost.cs` | window, tray, frame clock, autostart, offscreen `--shot` renderer |

`CrimsonEyeNative.exe --shot --out frame.png --size 1920x1080 --time 150`
renders one frame offscreen without touching the desktop (see the comment on
`Shot` in `NativeHost.cs` for the other flags). The per-15s `perf` line in
`%TEMP%\crimson-eye-native.log` carries fps and a per-stage millisecond
breakdown.

## Statistics

**Size**

| | |
|---|---|
| Native engine source | 5 C# files, 5,760 lines (~258 KB) |
| Built executable | 166 KB (`CrimsonEyeNative.exe`), single file, no installer |
| Runtime dependencies | none beyond the .NET Framework 4 that ships with Windows |
| Palette | 6 colour families × 7 brightness levels |
| Script band | 24 runes |
| Garden | up to 16 roses, 3 briar strands |
| Instrumented draw stages | 29, timed every frame |

**Performance** — measured on a 1920×1080 desktop over one continuous 1 h 54 min
run (458 log samples, 0 exceptions):

| Metric | Value |
|---|---|
| Frame rate, resting | 24 fps target, 25.6 fps average in the log |
| Frame rate, hot | up to 60 fps (59.7 fps peak observed) |
| Frame time | 14.0 ms average per 15 s window (10.3 ms best, 21.3 ms worst average) |
| Software composite | 12.2 ms average |
| — the seal | 4.7 ms |
| — the page (dust, field, wisps, ash) | 2.9 ms |
| — DWM handoff | 1.7 ms |
| Memory | ~72 MB working set, steady |
| Crashes / exceptions | 0 |

Activity logged over the same run: 90 sleep/wake cycles, 514 resonance waves,
594 falling stars, 174 lock-ons and 1,719 ward-bleed drips.

The test machine was running at ~65–70% of its nominal clock for part of that
run (external load), so the frame times above are on the conservative side.

## Web versions

`index.html`, `main.js` and `styles.css` are the original browser versions of
the same eye (serve the folder and open it). They are kept for reference; the
native wallpaper is the finished article.

## Licence

[MIT](LICENSE) © 2026 Aditya Jat. You can use, modify, share and sell it freely;
keep the licence notice with any copy.
