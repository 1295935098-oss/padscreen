# PadScreen for Windows 1.0.15 · Installer revision 2

This installer packages the files from the public Windows ZIP. It does not compile a different version of PadScreen. It supports English and Simplified Chinese. The default folder is `%ProgramW6432%\PadScreen for Windows`. Setup creates a common desktop shortcut, a Start menu shortcut and a 64-bit Apps entry. It does not install drivers or start the server without an explicit choice.

## 选择安装位置 / Choose where to install

先从系统托盘退出 PadScreen。运行 `PadScreen-1.0.15-Setup-x64-r2.exe`，使用默认位置或点「浏览」选择本机磁盘上的新文件夹，然后点「安装」。安装程序会自动更新桌面和开始菜单快捷方式。重新运行可修复文件或更改安装位置。旧目录中自行添加的文件会留在原处。

Close PadScreen from the tray. Use **Browse** or enter a new folder on a local NTFS drive. The installer remembers the registered location. Run setup again to repair files in place or choose another folder to relocate the installed version. Portable copies in other folders are separate. Both installers contain the same app. Use revision 2 for a custom location.

Use a new folder or the app's registered folder. Avoid system directories, junctions, network paths and paths longer than 170 characters. Only the installed program files move. Settings and unrelated files stay in place. Close PadScreen before moving or uninstalling it.

For unattended deployment, use `/S`. To specify a custom directory, place `/D=D:\Apps\PadScreen` last without quotes. The installer requires administrator privileges.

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

Run **Build Windows App** on this branch and select the installer option. The optional job builds the installer on a disposable Windows runner and tests the directory page and cancellation, migration from the first installer, Chinese paths, shortcut creation, repair, locked-file rollback, uninstall, preservation of unrelated files and starting the local web client via the desktop shortcut. Only the tested EXE and its checksum are returned. The workflow has read-only repository permissions.

Close PadScreen via its tray menu before installing or removing the app. The virtual display driver, if separately installed, and saved user preferences are managed separately. Removing PadScreen leaves unrelated files alone.
