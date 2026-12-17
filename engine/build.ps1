# Builds the standalone Crimson Eye Wallpaper engine into ..\CrimsonEyeWallpaper
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$out  = Join-Path $root "CrimsonEyeWallpaper"
$sdk  = Join-Path $root ".engine\tmp\wv2"
$csc  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $sdk)) { throw "WebView2 SDK missing at $sdk" }

New-Item -ItemType Directory -Force -Path $out | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $out "app") | Out-Null

Copy-Item (Join-Path $sdk "lib\net462\Microsoft.Web.WebView2.Core.dll")     $out -Force
Copy-Item (Join-Path $sdk "lib\net462\Microsoft.Web.WebView2.WinForms.dll") $out -Force
Copy-Item (Join-Path $sdk "runtimes\win-x64\native\WebView2Loader.dll")      $out -Force

& $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output `
    "/out:$out\CrimsonEyeWallpaper.exe" `
    "/win32icon:$(Join-Path $PSScriptRoot 'icon.ico')" `
    "/r:$out\Microsoft.Web.WebView2.Core.dll" `
    "/r:$out\Microsoft.Web.WebView2.WinForms.dll" `
    "/r:System.dll" "/r:System.Core.dll" "/r:System.Drawing.dll" "/r:System.Windows.Forms.dll" `
    (Join-Path $PSScriptRoot "Host.cs")

if ($LASTEXITCODE -ne 0) { throw "compile failed ($LASTEXITCODE)" }

Copy-Item (Join-Path $root "index.html")  (Join-Path $out "app") -Force
Copy-Item (Join-Path $root "styles.css")  (Join-Path $out "app") -Force
Copy-Item (Join-Path $root "main.js")     (Join-Path $out "app") -Force

Copy-Item (Join-Path $PSScriptRoot "README.txt")  $out -Force
Copy-Item (Join-Path $PSScriptRoot "shortcut.vbs") (Join-Path $out "Create Shortcuts.vbs") -Force

@'
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
here = fso.GetParentFolderName(WScript.ScriptFullName)
shell.CurrentDirectory = here
shell.Run """" & here & "\CrimsonEyeWallpaper.exe""", 0, False
'@ | Set-Content (Join-Path $out "Start Crimson Eye Wallpaper.vbs") -Encoding ASCII

Write-Output "built -> $out"
Get-ChildItem $out | Select-Object Name, Length
