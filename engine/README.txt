CRIMSON EYE SEAL - desktop wallpaper
====================================

An interactive ASCII eye that lives behind your desktop icons. It is not a
browser tab and not a website: it is a small native window that Windows treats
as part of the desktop, so your icons, right-click menu and shortcuts all keep
working normally.

START IT
  Double-click "Start Crimson Eye Wallpaper.vbs"
  (or run CrimsonEyeWallpaper.exe directly)

  It appears behind the icons and adds a small red eye to the notification area
  (the tray, bottom-right, possibly behind the ^ arrow).

INTERACT
  Double-click the tray icon, or press Ctrl+Alt+E.
  The seal lifts off the desktop into a normal full-screen window with the full
  interface. Drag the window edges? There are none, it is borderless.

  While interacting:
    move the mouse    the eye follows your cursor
    hold the mouse    the seal charges and pulses when released
    scroll wheel      zoom in / out
    space             blink
    F                 fullscreen
    H                 hide / show the interface
    W                 wallpaper-style view
    ESC               put it back on the desktop

  On the desktop itself the eye still follows the cursor and still answers a
  press-and-hold near the seal, so the wallpaper is alive without getting in the
  way of icons, dragging files or double-clicking shortcuts.

TRAY MENU
  Interact              same as Ctrl+Alt+E / double-click
  Blink now             force a blink
  Pulse now             force a pulse
  Pause animation       freeze the animation (uses almost no CPU)
  Reload renderer       if the art ever stops updating
  Start with Windows    launch automatically at sign-in
  Wallpaper folder      open the folder that holds the page
  Exit                  stop the wallpaper completely

NOTES
  - The seal only follows your cursor while the desktop has focus. While you
    work in another window it stops watching you and drifts on its own, which
    also lets it rest at a lower frame rate.
  - The animation rests at 24 fps on the desktop and rises to 60 fps while
    the cursor is moving or the seal is being fed, and it pauses when a
    full-screen window covers the desktop or the screen is locked.
  - If Explorer restarts or the resolution changes, the wallpaper re-attaches
    itself within a few seconds.
  - "Start with Windows" is on. It lives in your own account's startup list,
    so it needs no administrator rights. Turn it off from the tray menu, or
    from Task Manager > Startup apps. If you move this folder, toggle it off
    and on again so the stored path is updated.
  - Windows only. Requires the WebView2 runtime, which ships with Windows 11.

UNINSTALL
  Tray menu -> Exit, then delete this whole folder.
  If you enabled "Start with Windows", turn it off first (or delete the
  CrimsonEyeWallpaper value under
  HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run).

TROUBLESHOOTING
  Log: %TEMP%\crimson-eye-wallpaper.log
  If the wallpaper is missing after logging in, run the launcher again - a
  second copy of the app simply exits.
