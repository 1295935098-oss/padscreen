# PadScreen for Windows 1.0.15 · Installer

This installer packages the files from the public Windows ZIP. It does not compile a different version of PadScreen. It supports English and Simplified Chinese. It installs to `%ProgramW6432%\PadScreen for Windows` and creates a common desktop shortcut, a Start menu shortcut and a 64-bit Apps entry. It does not install drivers or start the server without an explicit choice.

## Local build on Windows x64

Download the [1.0.15 portable Windows ZIP](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-Windows-x64.zip) and the [NSIS 3.13 portable ZIP](https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip) to the same folder. Use Python 3.11 or later from the repository root. Set `$downloads` to the directory containing the two files.

```powershell
$downloads = Join-Path $HOME 'Downloads'
$win = Join-Path $downloads 'PadScreen-1.0.15-Windows-x64.zip'
$nsis = Join-Path $downloads 'nsis-3.13.zip'
python -X utf8 -B packaging/windows/test_package.py "$win"
python -X utf8 -B packaging/windows/package_setup.py --zip "$win" --nsis "$nsis" --out ./dist/installer
```

The build checks both ZIP hashes and the compiler hash. It produces an unsigned EXE and a SHA-256 file. The installer has an embedded timestamp, so use the published checksum to verify the actual release download.

## Verification

Run **Build Windows App** on this branch and select the installer option. The optional job builds the installer on a disposable Windows runner and tests installation, shortcut creation, repair, locked-file rollback, uninstall, preservation of unrelated files and starting the local web client via the desktop shortcut. Only the tested EXE and its checksum are returned. The workflow has read-only repository permissions.

Close PadScreen via its tray menu before installing or removing the app. The virtual display driver, if separately installed, and saved user preferences are managed separately. Removing PadScreen leaves unrelated files alone.
