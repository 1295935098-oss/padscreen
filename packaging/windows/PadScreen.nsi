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
!include "FileFunc.nsh"
!include "payload.nsh"

!define APP "PadScreen for Windows"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\PadScreen.Windows.1295935098-oss"
!define DESK "$DESKTOP\PadScreen.lnk"
!define MENU "$SMPROGRAMS\PadScreen.lnk"
!define HOMEPAGE "https://github.com/1295935098-oss/padscreen"
Name "PadScreen Beta 1 ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$PROGRAMFILES64\${APP}"
BrandingText "PadScreen Beta 1   ·   Windows x64   ·   ${VERSION}"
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
Var FromDir
Var Candidate
Var Checked
Var DirHint

!define MUI_ICON "input\padscreen.ico"
!define MUI_UNICON "input\padscreen.ico"
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ValidateSelection
!define MUI_DIRECTORYPAGE_TEXT_TOP "$DirHint"
!insertmacro MUI_PAGE_DIRECTORY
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

LangString Ready ${LANG_ENGLISH} "PadScreen Beta 1 is ready"
LangString Ready ${LANG_SIMPCHINESE} "PadScreen 测试版安装完成"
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

LangString ChooseLocation ${LANG_ENGLISH} "Select a new folder on a local drive, or use the default below. Setup creates desktop and Start menu shortcuts."
LangString ChooseLocation ${LANG_SIMPCHINESE} "可以使用默认位置，或点击“浏览”选择本机其他磁盘上的新文件夹。安装后会自动创建桌面和开始菜单快捷方式。"
LangString MoveLocation ${LANG_ENGLISH} "Keep the current folder to repair PadScreen. Choose a new folder to move the app. Other files stay in their original location."
LangString MoveLocation ${LANG_SIMPCHINESE} "保留当前路径即可修复安装。选择新文件夹可移动 PadScreen，快捷方式会自动更新，其他文件仍留在原目录。"
LangString UnsafeFolder ${LANG_ENGLISH} "Select a new folder on a local NTFS drive. Avoid system folders, existing folders, links, and paths longer than 170 characters."
LangString UnsafeFolder ${LANG_SIMPCHINESE} "请选择本机 NTFS 磁盘上的新文件夹。请避开系统目录、已存在的其他文件夹和目录链接，完整路径不超过 170 个字符。"
LangString OldMissing ${LANG_ENGLISH} "The previous installation directory is unavailable or has changed. Check the drive and path before continuing."
LangString OldMissing ${LANG_SIMPCHINESE} "原安装位置无法访问或已改变。请检查原磁盘和安装路径后重试。"

; Reject links and unexpected file objects in directories we will write.
; Missing paths are allowed during a new install or repair.
!macro CheckPlainPath DIR FAIL
  StrCpy $6 "${DIR}"
  System::Call 'kernel32::GetFileAttributesW(w r6) i.r7 ?e'
  Pop $8
  ${If} $7 = -1
    ${If} $8 != 2
    ${AndIf} $8 != 3
      Goto ${FAIL}
    ${EndIf}
  ${Else}
    IntOp $8 $7 & 0x410
    IntCmp $8 16 +2
      Goto ${FAIL}
  ${EndIf}
!macroend

!macro PathFunctions PREFIX
Function ${PREFIX}CheckLocation
  StrCpy $Checked 0
  StrLen $0 $Candidate
  IntCmp $0 4 0 rejected
  IntCmp $0 170 0 0 rejected
  StrCpy $0 $Candidate 2 1
  StrCmp $0 ":\" 0 rejected
  StrCpy $0 $Candidate 3
  System::Call 'kernel32::GetDriveTypeW(w r0) i.r1'
  IntCmp $1 3 +2
    Goto rejected
  ; Refuse volumes that cannot protect the elevated binaries with ACLs.
  System::Call 'kernel32::GetVolumeInformationW(w r0, p 0, i 0, p 0, p 0, *i .r2, p 0, i 0) i.r1'
  StrCmp $1 0 rejected
  IntOp $2 $2 & 8
  StrCmp $2 0 rejected
  ; NSIS GetFullPathName requires the last path component to exist.
  ; Normalize lexically with Win32 so new folders can be selected safely.
  StrCpy $0 "$Candidate"
  System::Call 'kernel32::GetFullPathNameW(w r0, i ${NSIS_MAX_STRLEN}, w .r1, p 0) i.r2'
  StrCmp $2 0 rejected
  StrCmp "$1" "$Candidate" 0 rejected
  StrCmp "$0" "$PROGRAMFILES64" rejected
  StrCmp "$0" "$PROGRAMFILES32" rejected
  StrCmp "$0" "$COMMONFILES64" rejected
  StrCmp "$0" "$COMMONFILES32" rejected
  ; Check every ancestor, including those created between page and install.
  StrCpy $3 "$Candidate"
  loop:
    StrLen $4 "$3"
    IntCmp $4 3 checked checked
    StrCmp "$3" "$WINDIR" rejected
    StrCpy $4 "$3" 1 -1
    StrCmp $4 "." rejected
    StrCmp $4 " " rejected
    StrCmp $4 "\" rejected
    !insertmacro CheckPlainPath "$3" rejected
    ${GetParent} "$3" $4
    StrCmp "$4" "$3" rejected
    StrCpy $3 "$4"
    Goto loop
  checked:
    !insertmacro CheckDirectories "$Candidate" rejected
    StrCpy $Checked 1
  rejected:
FunctionEnd
!macroend

!insertmacro PathFunctions ""
!insertmacro PathFunctions "un."

; A new destination must not be an unrelated existing directory. Protect
; the app folder as it is created, without changing ACLs on the parent.
Function CreateAppFolder
  StrCpy $Checked 0
  ${If} "$Owner" == "$INSTDIR"
    IfFileExists "$INSTDIR\*.*" created
  ${EndIf}
  ${GetParent} "$INSTDIR" $0
  StrLen $1 "$0"
  ${If} $1 > 3
    ClearErrors
    CreateDirectory "$0"
    IfErrors failed
  ${EndIf}
  StrCpy $Candidate "$INSTDIR"
  Call CheckLocation
  StrCmp $Checked 1 0 failed
  StrCpy $Checked 0
  System::Call 'advapi32::ConvertStringSecurityDescriptorToSecurityDescriptorW(w "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)", i 1, *p .r2, p 0) i.r3'
  StrCmp $3 0 failed
  System::Call '*(i 12, p r2, i 0) p.r4'
  StrCpy $0 "$INSTDIR"
  System::Call 'kernel32::CreateDirectoryW(w r0, p r4) i.r5'
  System::Free $4
  System::Call 'kernel32::LocalFree(p r2)'
  StrCmp $5 0 failed
  created:
    StrCpy $Checked 1
  failed:
FunctionEnd

!macro CommonInit INITPREFIX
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
  ${If} "$Owner" != ""
    ReadRegStr $0 HKLM "${ARP}" "UninstallString"
    StrCmp $0 '"$Owner\Uninstall.exe"' 0 invalidOld
    ReadRegStr $0 HKLM "${ARP}" "DisplayName"
    StrCmp "$0" "${APP}" 0 invalidOld
    StrCpy $Candidate "$Owner"
    Call ${INITPREFIX}CheckLocation
    StrCmp $Checked 1 0 invalidOld
    IfFileExists "$Owner\.setup-new" conflict
    IfFileExists "$Owner\.setup-restore" conflict
    IfFileExists "$Owner\.setup-new\*.*" conflict
    IfFileExists "$Owner\.setup-restore\*.*" conflict
  ${EndIf}
  Goto initOK
  invalidOld:
    MessageBox MB_OK|MB_ICONSTOP "$(OldMissing)" /SD IDOK
    SetErrorLevel 1638
    Abort
  initOK:
!macroend

!macro EnsureClosed
  checkRunning:
    System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "PadScreen.SingleInstance.v1") p.r0'
    ${If} $0 P<> 0
      System::Call 'kernel32::CloseHandle(p r0)'
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(Running)" /SD IDCANCEL IDRETRY checkRunning
      SetErrorLevel 1618
      Abort
    ${EndIf}
!macroend

!macro RejectConflict
  conflict:
    MessageBox MB_OK|MB_ICONSTOP "$(Conflict)" /SD IDOK
    SetErrorLevel 1638
    Abort
!macroend

Function .onInit
  !insertmacro CommonInit ""
  !insertmacro EnsureClosed
  ${If} $Owner == ""
    IfFileExists "${DESK}" conflict
    IfFileExists "${MENU}" conflict
    StrCpy $DirHint "$(ChooseLocation)"
  ${Else}
    StrCpy $DirHint "$(MoveLocation)"
    ; /D=path overrides the initial selection for silent installation.
    ${If} "$INSTDIR" == "$PROGRAMFILES64\${APP}"
      StrCpy $INSTDIR "$Owner"
    ${EndIf}
  ${EndIf}
  Return
  !insertmacro RejectConflict
FunctionEnd

Function CheckDestination
  StrCpy $Candidate "$INSTDIR"
  Call CheckLocation
  StrCmp $Checked 1 0 done
  ${If} "$Owner" != "$INSTDIR"
    ; Never move into our own staging tree or beneath the old install.
    ${If} "$Owner" != ""
      StrCpy $0 "$Owner\"
      StrLen $1 $0
      StrCpy $2 "$INSTDIR" $1
      ${If} $2 == $0
        StrCpy $Checked 0
        Return
      ${EndIf}
    ${EndIf}
    StrCpy $0 "$INSTDIR"
    System::Call 'kernel32::GetFileAttributesW(w r0) i.r1'
    StrCmp $1 -1 done
    StrCpy $Checked 0
  ${EndIf}
  done:
FunctionEnd

Function ValidateSelection
  Call CheckDestination
  ${If} $Checked != 1
    MessageBox MB_OK|MB_ICONEXCLAMATION "$(UnsafeFolder)"
    Abort
  ${EndIf}
FunctionEnd

Function un.onInit
  !insertmacro CommonInit "un."
  StrCmp "$Owner" "" conflict
  StrCmp "$Owner" "$INSTDIR" 0 conflict
  !insertmacro EnsureClosed
  StrCpy $Previous "$INSTDIR\.setup-restore"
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
  ; Store original files on their original drive, even during relocation.
  ${If} ${FileExists} "$FromDir\${REL}"
    ClearErrors
    Rename "$FromDir\${REL}" "$Previous\${REL}"
    IfErrors rollback
  ${EndIf}
  ClearErrors
  Rename "$Stage\${REL}" "$INSTDIR\${REL}"
  IfErrors rollback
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
  ${IfNot} ${FileExists} "$Stage\${REL}"
    Rename "$INSTDIR\${REL}" "$Stage\${REL}"
  ${EndIf}
  ${If} ${FileExists} "$Previous\${REL}"
    Rename "$Previous\${REL}" "$FromDir\${REL}"
  ${EndIf}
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

!macro WriteRegistration FOLDER
  WriteRegStr HKLM "${ARP}" "DisplayName" "${APP}"
  WriteRegStr HKLM "${ARP}" "Publisher" "PadScreen"
  WriteRegStr HKLM "${ARP}" "InstallLocation" "${FOLDER}"
  WriteRegStr HKLM "${ARP}" "DisplayIcon" '"${FOLDER}\PadScreen.exe",0'
  WriteRegStr HKLM "${ARP}" "UninstallString" '"${FOLDER}\Uninstall.exe"'
  WriteRegStr HKLM "${ARP}" "QuietUninstallString" '"${FOLDER}\Uninstall.exe" /S'
  WriteRegStr HKLM "${ARP}" "URLInfoAbout" "${HOMEPAGE}"
  WriteRegDWORD HKLM "${ARP}" "NoModify" 1
  WriteRegDWORD HKLM "${ARP}" "NoRepair" 1
  WriteRegDWORD HKLM "${ARP}" "EstimatedSize" ${SIZE_KIB}
  WriteRegStr HKLM "${ARP}" "DisplayVersion" "${VERSION}-beta1"
!macroend

Section "PadScreen"
  StrCpy $HaveLinks 0
  StrCpy $RegistryTouched 0
  !insertmacro EnsureClosed
  Call CheckDestination
  ${If} $Checked != 1
    MessageBox MB_OK|MB_ICONSTOP "$(UnsafeFolder)" /SD IDOK
    SetErrorLevel 1638
    Abort
  ${EndIf}
  StrCpy $FromDir "$INSTDIR"
  ${If} $Owner != ""
    StrCpy $Candidate "$Owner"
    Call CheckLocation
    StrCmp $Checked 1 0 unavailable
    IfFileExists "$Owner\*.*" 0 unavailable
    StrCpy $FromDir "$Owner"
  ${EndIf}
  StrCpy $Stage "$INSTDIR\.setup-new"
  StrCpy $Previous "$FromDir\.setup-restore"
  IfFileExists "$Stage" unavailable
  IfFileExists "$Previous" unavailable
  Call CreateAppFolder
  StrCmp $Checked 1 0 unavailable
  SetOverwrite try
  ClearErrors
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
  !insertmacro WriteRegistration "$INSTDIR"
  IfErrors rollback
  !insertmacro Payload DiscardOld
  Delete "$Previous\Desktop.lnk"
  Delete "$Previous\Menu.lnk"
  !insertmacro CleanEmptyFolders "$Previous"
  !insertmacro CleanEmptyFolders "$Stage"
  ${If} "$FromDir" != "$INSTDIR"
    !insertmacro CleanEmptyFolders "$FromDir"
  ${EndIf}
  SetErrorLevel 0
  Goto installed

  rollback:
    ${If} $RegistryTouched == 1
      ${If} $Owner == ""
        DeleteRegKey HKLM "${ARP}"
      ${Else}
        !insertmacro WriteRegistration "$Owner"
      ${EndIf}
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
  unavailable:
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
