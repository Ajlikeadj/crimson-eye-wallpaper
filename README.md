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

## Web versions

`index.html`, `main.js` and `styles.css` are the original browser versions of
the same eye (serve the folder and open it). They are kept for reference; the
native wallpaper is the finished article.

## Licence

No licence file is included — all rights reserved by the author unless one is
added.
