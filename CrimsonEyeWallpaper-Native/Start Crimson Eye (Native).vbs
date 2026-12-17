' Adds "Crimson Eye Wallpaper" shortcuts to the Desktop and Start menu.
Option Explicit

Dim shell, fso, here, exePath, desktop, programs
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

here = fso.GetParentFolderName(WScript.ScriptFullName)
exePath = here & "\CrimsonEyeNative.exe"

If Not fso.FileExists(exePath) Then
  MsgBox "CrimsonEyeNative.exe was not found next to this script." & vbCrLf & _
         "Keep the shortcut maker inside the CrimsonEyeWallpaper-Native folder.", 48, "Crimson Eye Seal"
  WScript.Quit 1
End If

desktop = shell.SpecialFolders("Desktop")
programs = shell.SpecialFolders("Programs")

MakeShortcut desktop & "\Crimson Eye Wallpaper.lnk"
MakeShortcut programs & "\Crimson Eye Wallpaper.lnk"

MsgBox "Shortcuts created on the Desktop and in the Start menu." & vbCrLf & vbCrLf & _
       "Double-click the shortcut any time to start the wallpaper. " & _
       "A second copy simply exits, so it is safe to double-click again.", _
       64, "Crimson Eye Seal"

Sub MakeShortcut(path)
  Dim s
  Set s = shell.CreateShortcut(path)
  s.TargetPath = exePath
  s.WorkingDirectory = here
  s.IconLocation = exePath & ",0"
  s.Description = "Crimson Eye Seal - interactive ASCII desktop wallpaper"
  s.WindowStyle = 1
  s.Save
End Sub
