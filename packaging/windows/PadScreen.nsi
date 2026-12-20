Unicode true
ManifestDPIAware true
RequestExecutionLevel admin
CRCCheck force
SetCompressor zlib
ShowInstDetails nevershow
ShowUninstDetails nevershow
SetDatablockOptimize on
!include "MUI2.nsh"
!include "x64.nsh"
!include "payload.nsh"

!define APP "PadScreen for Windows"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\PadScreen.Windows.1295935098-oss"
!define DESK "$DESKTOP\PadScreen.lnk"
!define MENU "$SMPROGRAMS\PadScreen.lnk"
!define HOMEPAGE "https://github.com/1295935098-oss/padscreen"
Name "PadScreen ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$PROGRAMFILES64\${APP}"
BrandingText "PadScreen   ·   Windows x64   ·   ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=0 "ProductName" "${APP}"
VIAddVersionKey /LANG=0 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=0 "FileDescription" "PadScreen Setup · Windows x64"
VIAddVersionKey /LANG=0 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=0 "LegalCopyright" "Copyright © 2026 PadScreen"
VIAddVersionKey /LANG=0 "CompanyName" "PadScreen"

Var Stage
Var Previous
Var Owner
Var HasMutex
Var HaveLinks
Var RegistryTouched

!define MUI_ICON "input\padscreen.ico"
!define MUI_UNICON "input\padscreen.ico"
!define MUI_INSTFILESPAGE_FINISHHEADER_TEXT "$(Ready)"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "$(Ready)"
!define MUI_FINISHPAGE_TEXT "$(HowToStart)"
!define MUI_FINISHPAGE_RUN "$INSTDIR\PadScreen.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_RUN_TEXT "$(StartApp)"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"

LangString Ready ${LANG_ENGLISH} "PadScreen is ready"
LangString Ready ${LANG_SIMPCHINESE} "PadScreen 安装完成"
LangString HowToStart ${LANG_ENGLISH} "Open PadScreen from your desktop or Start menu.$\r$\n$\r$\nUse the address and PIN shown on your PC to connect your tablet or browser.$\r$\n$\r$\nIf you need a virtual display, install the driver from the Windows app."
LangString HowToStart ${LANG_SIMPCHINESE} "桌面和开始菜单已创建 PadScreen 快捷方式。$\r$\n$\r$\n打开 PadScreen，使用电脑上显示的地址和 PIN 连接平板或浏览器。$\r$\n$\r$\n需要虚拟副屏时，再在电脑端选择“安装虚拟显示器”。"
LangString StartApp ${LANG_ENGLISH} "Launch PadScreen now"
LangString StartApp ${LANG_SIMPCHINESE} "现在启动 PadScreen"
LangString Need64 ${LANG_ENGLISH} "PadScreen requires 64-bit Windows."
LangString Need64 ${LANG_SIMPCHINESE} "请在 64 位 Windows 电脑上安装 PadScreen。"
LangString Busy ${LANG_ENGLISH} "Another PadScreen setup is already running."
LangString Busy ${LANG_SIMPCHINESE} "另一个 PadScreen 安装程序正在运行。"
LangString Running ${LANG_ENGLISH} "PadScreen is running. Right-click its system tray icon, choose Exit, then click Retry."
LangString Running ${LANG_SIMPCHINESE} "PadScreen 正在运行。请右键单击任务栏托盘中的 PadScreen 图标，选择“退出”，再点“重试”。"
LangString Conflict ${LANG_ENGLISH} "The installation folder or a PadScreen shortcut is already in use. No files were replaced."
LangString Conflict ${LANG_SIMPCHINESE} "安装目录或同名快捷方式已被占用。请先核对原有文件，安装程序没有替换它们。"
LangString Failed ${LANG_ENGLISH} "Setup could not finish. Check free space and close programs using PadScreen files before trying again."
LangString Failed ${LANG_SIMPCHINESE} "安装未完成。请检查磁盘空间，关闭占用 PadScreen 文件的程序后再试。"
LangString NotRemoved ${LANG_ENGLISH} "Some program files are in use. Close PadScreen and run the uninstaller again."
LangString NotRemoved ${LANG_SIMPCHINESE} "部分程序文件仍在使用。请退出 PadScreen 后重新卸载。"

; Both programs use one protected, fixed folder. Ignore /D and never trust
; a path from a registry entry as the destination of a file operation.
!macro CommonInit
  System::Call 'kernel32::GetUserDefaultUILanguage() i.r0'
  IntOp $0 $0 & 1023
  StrCpy $LANGUAGE ${LANG_ENGLISH}
  ${If} $0 = 4
    StrCpy $LANGUAGE ${LANG_SIMPCHINESE}
  ${EndIf}
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "$(Need64)" /SD IDOK
    SetErrorLevel 1633
    Abort
  ${EndIf}
  SetRegView 64
  SetShellVarContext all
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Global\PadScreen.Windows.Setup.1295935098") p.r0 ?e'
  Pop $1
  StrCpy $HasMutex $0
  ${If} $HasMutex P= 0
  ${OrIf} $1 = 183
    MessageBox MB_OK|MB_ICONEXCLAMATION "$(Busy)" /SD IDOK
    SetErrorLevel 1618
    Abort
  ${EndIf}
  ReadRegStr $Owner HKLM "${ARP}" "InstallLocation"
  StrCpy $Stage "$INSTDIR\.setup-new"
  StrCpy $Previous "$INSTDIR\.setup-restore"
  IfFileExists "$Stage" conflict
  IfFileExists "$Stage\*.*" conflict
  IfFileExists "$Previous" conflict
  IfFileExists "$Previous\*.*" conflict
  checkRunning:
    System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "PadScreen.SingleInstance.v1") p.r0'
    ${If} $0 P<> 0
      System::Call 'kernel32::CloseHandle(p r0)'
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(Running)" /SD IDCANCEL IDRETRY checkRunning
      SetErrorLevel 1618
      Abort
    ${EndIf}
!macroend

!macro RejectExisting REL
  IfFileExists "$INSTDIR\${REL}" conflict
!macroend

!macro RejectConflict
  conflict:
    MessageBox MB_OK|MB_ICONSTOP "$(Conflict)" /SD IDOK
    SetErrorLevel 1638
    Abort
!macroend

Function .onInit
  StrCpy $INSTDIR "$PROGRAMFILES64\${APP}"
  !insertmacro CommonInit
  ${If} $Owner == ""
    IfFileExists "${DESK}" conflict
    IfFileExists "${MENU}" conflict
    !insertmacro Payload RejectExisting
  ${ElseIf} $Owner != $INSTDIR
    Goto conflict
  ${EndIf}
  Return
  !insertmacro RejectConflict
FunctionEnd

Function un.onInit
  StrCmp "$INSTDIR" "$PROGRAMFILES64\${APP}" +2
    Goto conflict
  !insertmacro CommonInit
  StrCmp "$Owner" "$INSTDIR" +2
    Goto conflict
  Return
  !insertmacro RejectConflict
FunctionEnd

; The generated manifest is the only file list used for extraction, upgrades
; and uninstall. Do not recurse through a user folder or delete "*.dll".
!macro CheckFile REL SIZE
  IfErrors stageFailed
  ClearErrors
  FileOpen $0 "$Stage\${REL}" r
  IfErrors stageFailed
  FileSeek $0 0 END $1
  FileClose $0
  IntCmp $1 ${SIZE} +2
    Goto stageFailed
!macroend

!macro PutOne DEST REL
  ${If} ${FileExists} "${DEST}"
    ClearErrors
    Rename "${DEST}" "$Previous\${REL}"
    IfErrors rollback
  ${EndIf}
  ClearErrors
  Rename "$Stage\${REL}" "${DEST}"
  IfErrors rollback
!macroend

!macro PutApp REL
  !insertmacro PutOne "$INSTDIR\${REL}" "${REL}"
!macroend

!macro RestoreOne DEST REL
  ; If the staged file is still there, the rename did not take place.
  ${IfNot} ${FileExists} "$Stage\${REL}"
    Rename "${DEST}" "$Stage\${REL}"
  ${EndIf}
  ${If} ${FileExists} "$Previous\${REL}"
    Rename "$Previous\${REL}" "${DEST}"
  ${EndIf}
!macroend

!macro RestoreApp REL
  !insertmacro RestoreOne "$INSTDIR\${REL}" "${REL}"
!macroend
!macro DiscardOld REL
  Delete "$Previous\${REL}"
!macroend
!macro DiscardNew REL
  Delete "$Stage\${REL}"
!macroend
!macro TakeOne DEST REL
  ${If} ${FileExists} "${DEST}"
    ClearErrors
    Rename "${DEST}" "$Previous\${REL}"
    IfErrors restoreUninstall
  ${EndIf}
!macroend
!macro TakeApp REL
  !insertmacro TakeOne "$INSTDIR\${REL}" "${REL}"
!macroend
!macro ReturnOne DEST REL
  ${If} ${FileExists} "$Previous\${REL}"
    Rename "$Previous\${REL}" "${DEST}"
  ${EndIf}
!macroend
!macro ReturnApp REL
  !insertmacro ReturnOne "$INSTDIR\${REL}" "${REL}"
!macroend

Section "PadScreen"
  StrCpy $HaveLinks 0
  StrCpy $RegistryTouched 0
  SetOverwrite try
  ClearErrors
  CreateDirectory "$INSTDIR"
  CreateDirectory "$Stage"
  CreateDirectory "$Previous"
  !insertmacro Layout "$Previous"
  !insertmacro Layout "$Stage"
  IfErrors stageFailed
  !insertmacro ExtractPayload
  SetOutPath "$INSTDIR"
  ClearErrors
  WriteUninstaller "$Stage\Uninstall.exe"
  IfErrors stageFailed
  !insertmacro Layout "$INSTDIR"
  IfErrors stageFailed

  !insertmacro Payload PutApp
  ; The shortcut working directory is NSIS's current output directory.
  SetOutPath "$INSTDIR"
  ClearErrors
  CreateShortCut "$Stage\Desktop.lnk" "$INSTDIR\PadScreen.exe" "" "$INSTDIR\PadScreen.exe" 0 SW_SHOWNORMAL "" "${APP}"
  IfErrors rollback
  CreateShortCut "$Stage\Menu.lnk" "$INSTDIR\PadScreen.exe" "" "$INSTDIR\PadScreen.exe" 0 SW_SHOWNORMAL "" "${APP}"
  IfErrors rollback
  StrCpy $HaveLinks 1
  !insertmacro PutOne "${DESK}" "Desktop.lnk"
  !insertmacro PutOne "${MENU}" "Menu.lnk"

  StrCpy $RegistryTouched 1
  ClearErrors
  WriteRegStr HKLM "${ARP}" "DisplayName" "${APP}"
  WriteRegStr HKLM "${ARP}" "Publisher" "PadScreen"
  WriteRegStr HKLM "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${ARP}" "DisplayIcon" '"$INSTDIR\PadScreen.exe",0'
  WriteRegStr HKLM "${ARP}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${ARP}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegStr HKLM "${ARP}" "URLInfoAbout" "${HOMEPAGE}"
  WriteRegDWORD HKLM "${ARP}" "NoModify" 1
  WriteRegDWORD HKLM "${ARP}" "NoRepair" 1
  WriteRegDWORD HKLM "${ARP}" "EstimatedSize" ${SIZE_KIB}
  WriteRegStr HKLM "${ARP}" "DisplayVersion" "${VERSION}"
  IfErrors rollback
  !insertmacro Payload DiscardOld
  Delete "$Previous\Desktop.lnk"
  Delete "$Previous\Menu.lnk"
  !insertmacro CleanEmptyFolders "$Previous"
  !insertmacro CleanEmptyFolders "$Stage"
  SetErrorLevel 0
  Goto installed

  rollback:
    ${If} $RegistryTouched == 1
    ${AndIf} $Owner == ""
      DeleteRegKey HKLM "${ARP}"
    ${EndIf}
    ${If} $HaveLinks == 1
      !insertmacro RestoreOne "${DESK}" "Desktop.lnk"
      !insertmacro RestoreOne "${MENU}" "Menu.lnk"
    ${EndIf}
    !insertmacro Payload RestoreApp
  stageFailed:
    SetOutPath "$TEMP"
    !insertmacro Payload DiscardNew
    Delete "$Stage\Desktop.lnk"
    Delete "$Stage\Menu.lnk"
    !insertmacro CleanEmptyFolders "$Stage"
    ; Failed restores remain recoverable. Only empty directories are removed.
    !insertmacro CleanEmptyFolders "$Previous"
    !insertmacro CleanEmptyFolders "$INSTDIR"
    MessageBox MB_OK|MB_ICONSTOP "$(Failed)" /SD IDOK
    SetErrorLevel 1603
    Abort
  installed:
SectionEnd

Section "Uninstall"
  ; A locked file must leave the original installation and shortcuts usable.
  SetOutPath "$TEMP"
  ClearErrors
  CreateDirectory "$Previous"
  !insertmacro Layout "$Previous"
  IfErrors notRemoved
  !insertmacro Payload TakeApp
  !insertmacro TakeOne "${DESK}" "Desktop.lnk"
  !insertmacro TakeOne "${MENU}" "Menu.lnk"
  ClearErrors
  DeleteRegKey HKLM "${ARP}"
  IfErrors restoreUninstall
  !insertmacro Payload DiscardOld
  Delete "$Previous\Desktop.lnk"
  Delete "$Previous\Menu.lnk"
  !insertmacro CleanEmptyFolders "$Previous"
  !insertmacro CleanEmptyFolders "$INSTDIR"
  SetErrorLevel 0
  Goto done

  restoreUninstall:
    !insertmacro ReturnOne "${DESK}" "Desktop.lnk"
    !insertmacro ReturnOne "${MENU}" "Menu.lnk"
    !insertmacro Payload ReturnApp
  notRemoved:
    !insertmacro CleanEmptyFolders "$Previous"
    MessageBox MB_OK|MB_ICONSTOP "$(NotRemoved)" /SD IDOK
    SetErrorLevel 1603
    Abort
  done:
SectionEnd
