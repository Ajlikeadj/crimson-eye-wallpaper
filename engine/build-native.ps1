# Builds the native (GDI+) Crimson Eye Wallpaper engine into ..\CrimsonEyeWallpaper-Native
# Runs alongside the WebView2 build: separate exe, no browser runtime, no app\ folder.
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$out  = Join-Path $root "CrimsonEyeWallpaper-Native"
$src  = $PSScriptRoot
$native = Join-Path $src "native"
$csc  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }
if (-not (Test-Path (Join-Path $native "Seal.cs"))) { throw "native sources missing at $native" }

New-Item -ItemType Directory -Force -Path $out | Out-Null

& $csc /nologo /target:winexe /platform:x64 /optimize+ /unsafe /utf8output `
    "/out:$out\CrimsonEyeNative.exe" `
    "/win32icon:$(Join-Path $src 'icon.ico')" `
    "/r:System.dll" "/r:System.Core.dll" "/r:System.Drawing.dll" "/r:System.Windows.Forms.dll" `
    (Join-Path $native "Canvas.cs") `
    (Join-Path $native "Seal.cs") `
    (Join-Path $native "SealEye.cs") `
    (Join-Path $native "SealRoses.cs") `
    (Join-Path $native "NativeHost.cs")

if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }

Copy-Item (Join-Path $src "README-NATIVE.txt") $out -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $src "shortcut-native.vbs") (Join-Path $out "Start Crimson Eye (Native).vbs") -Force -ErrorAction SilentlyContinue

Get-Item (Join-Path $out "CrimsonEyeNative.exe") | Select-Object FullName, Length, LastWriteTime
