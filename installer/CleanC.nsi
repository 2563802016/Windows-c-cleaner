Unicode true
RequestExecutionLevel user
ManifestDPIAware true
!include MUI2.nsh
!include nsDialogs.nsh
!include FileFunc.nsh
!include LogicLib.nsh
!include x64.nsh
!include WinVer.nsh
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\CleanC"
!define TITLE "CleanC · C 盘空间助手"
!define LNK "CleanC · C 盘空间助手.lnk"
!ifndef OUT
 !define OUT "..\CleanC-Setup.exe"
!endif
!ifndef EXE
 !define EXE "..\CleanC.exe"
!endif
Name "${TITLE}"
OutFile "${OUT}"
InstallDir "$LOCALAPPDATA\Programs\CleanC"
SetCompressor /SOLID lzma
CRCCheck force
BrandingText "CleanC   /   1.0.5"
VIProductVersion "1.0.5.0"
VIAddVersionKey "ProductName" "${TITLE}"
VIAddVersionKey "FileDescription" "CleanC 安装程序"
VIAddVersionKey "FileVersion" "1.0.5"
VIAddVersionKey "LegalCopyright" "CleanC · MIT License"
!define MUI_ICON "..\src\CleanC.ico"
!define MUI_UNICON "..\src\CleanC.ico"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP "header.bmp"
!define MUI_HEADERIMAGE_BITMAP_NOSTRETCH
!define MUI_FINISHPAGE_RUN "$INSTDIR\CleanC.exe"
!define MUI_FINISHPAGE_RUN_TEXT "启动 CleanC，查看 C 盘占用"
!define MUI_FINISHPAGE_TEXT "已为当前用户安装 CleanC。可以从开始菜单打开应用，或在 Windows 的已安装应用中卸载。"
!define MUI_WELCOMEFINISHPAGE_BITMAP "side.bmp"
Page custom ChoosePath SavePath
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Var Drive
Var EditPath
Var DesktopBox
Var WantDesktop
Var Previous
Var DefaultC
Var Choice
Var Problem

Function .onInit
  SetShellVarContext current
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "CleanC 需要 64 位 Windows 10 或更高版本。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_OK|MB_ICONSTOP "请先安装 .NET Framework 4.8 或更高版本。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  StrCpy $WantDesktop ${BST_CHECKED}
  StrCpy $DefaultC "$LOCALAPPDATA\Programs\CleanC"
  StrCpy $0 $DefaultC 2
  ${If} $0 != "C:"
    StrCpy $DefaultC "C:\CleanC"
    ${If} $INSTDIR == "$LOCALAPPDATA\Programs\CleanC"
      StrCpy $INSTDIR $DefaultC
    ${EndIf}
  ${EndIf}
  ReadRegStr $Previous HKCU "${ARP}" "InstallLocation"
  ${If} $Previous != ""
    StrCpy $INSTDIR $Previous
    ReadRegDWORD $WantDesktop HKCU "${ARP}" "Desktop"
  ${EndIf}
FunctionEnd

Function AddDrive
  ${NSD_CB_AddString} $Drive "$9"
  Push "Continue"
FunctionEnd

Function ChangeDrive
  Pop $0
  ${NSD_GetText} $Drive $Choice
  ${If} $Choice == "C:\"
    ${NSD_SetText} $EditPath "$DefaultC"
  ${Else}
    StrCpy $0 $Choice 2
    ${NSD_SetText} $EditPath "$0\CleanC"
  ${EndIf}
FunctionEnd

Function Browse
  Pop $0
  ${NSD_GetText} $EditPath $1
  nsDialogs::SelectFolderDialog "选择安装文件夹" "$1"
  Pop $1
  ${If} $1 == error
    Return
  ${EndIf}
  ${GetFileName} "$1" $2
  ${If} $2 != "CleanC"
    ${GetRoot} "$1" $2
    ${If} $1 == "$2\"
      StrCpy $1 "$2"
    ${EndIf}
    StrCpy $1 "$1\CleanC"
  ${EndIf}
  StrCpy $2 $1 3
  ${NSD_CB_SelectStringExact} $Drive "$2"
  ${NSD_SetText} $EditPath "$1"
FunctionEnd

Function ChoosePath
  !insertmacro MUI_HEADER_TEXT "安装 CleanC" "选择安装位置，完成后即可查看 C 盘空间。"
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 4u 58u 12u "安装磁盘"
  Pop $0
  ${NSD_CreateDropList} 57u 1u 76u 90u ""
  Pop $Drive
  ${GetDrives} "HDD" AddDrive
  StrCpy $0 $INSTDIR 3
  ${NSD_CB_SelectStringExact} $Drive "$0"
  ${NSD_OnChange} $Drive ChangeDrive
  ${NSD_CreateLabel} 0 30u 100% 11u "安装位置"
  Pop $0
  ${NSD_CreateDirRequest} 0 44u -56u 15u "$INSTDIR"
  Pop $EditPath
  ${NSD_CreateBrowseButton} -51u 43u 51u 17u "浏览…"
  Pop $1
  ${NSD_OnClick} $1 Browse
  ${If} $Previous != ""
    EnableWindow $Drive 0
    EnableWindow $EditPath 0
    EnableWindow $1 0
    ${NSD_CreateLabel} 0 66u 100% 19u "已检测到安装记录，将更新原位置。如需换盘，请先卸载。"
  ${Else}
    ${NSD_CreateLabel} 0 66u 100% 19u "仅为当前用户安装。更换安装磁盘后，扫描目标仍为 C 盘。"
  ${EndIf}
  Pop $0
  SetCtlColors $0 0x555C62 transparent
  ${NSD_CreateCheckbox} 0 96u 100% 13u "创建桌面快捷方式"
  Pop $DesktopBox
  ${NSD_SetState} $DesktopBox $WantDesktop
  nsDialogs::Show
FunctionEnd

Function ValidateDir
  StrCpy $Problem "请选择本机磁盘上的有效文件夹。"
  StrCpy $0 $INSTDIR 2 1
  StrCmp $0 ":\" 0 invalid
  StrLen $0 $INSTDIR
  IntCmp $0 3 invalid invalid
  IntCmp $0 225 invalid 0 invalid
  StrCpy $0 $INSTDIR 3
  System::Call 'kernel32::GetDriveTypeW(w r0)i.r1'
  StrCmp $1 3 0 invalid
  ClearErrors
  System::Call 'kernel32::GetFullPathNameW(w "$INSTDIR",i 1024,w .r0,p 0)i.r1'
  StrCmp $1 0 invalid
  StrCmp $0 $INSTDIR 0 invalid
  StrCpy $Problem "该文件夹已有文件。请选择新的空文件夹，以免覆盖现有内容。"
  ${If} $Previous == ""
    IfFileExists "$INSTDIR\*.*" 0 valid
    ${DirState} "$INSTDIR" $0
    StrCmp $0 0 valid invalid
  ${Else}
    StrCmp $INSTDIR $Previous valid invalid
  ${EndIf}
  valid:
  StrCpy $Problem ""
  invalid:
FunctionEnd

Function SavePath
  ${NSD_GetText} $EditPath $INSTDIR
  ${NSD_GetState} $DesktopBox $WantDesktop
  Call ValidateDir
  ${If} $Problem != ""
    MessageBox MB_ICONEXCLAMATION|MB_OK "$Problem"
    Abort
  ${EndIf}
FunctionEnd

Section "CleanC"
  Call ValidateDir
  ${If} $Problem != ""
    MessageBox MB_ICONSTOP|MB_OK "$Problem" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  ClearErrors
  SetOutPath "$INSTDIR"
  IfErrors failed
  File "${EXE}"
  File "/oname=LICENSE.txt" "..\LICENSE"
  File "..\THIRD-PARTY-NOTICES.txt"
  WriteUninstaller "$INSTDIR\Uninstall-CleanC.exe"
  IfErrors failed
  WriteRegStr HKCU "${ARP}" "DisplayName" "${TITLE}"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "1.0.5"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\CleanC.exe"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall-CleanC.exe"'
  WriteRegDWORD HKCU "${ARP}" "NoModify" 1
  WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
  WriteRegDWORD HKCU "${ARP}" "EstimatedSize" 800
  IfErrors failed
  IfFileExists "$SMPROGRAMS\${LNK}" menuDone
    CreateShortcut "$SMPROGRAMS\${LNK}" "$INSTDIR\CleanC.exe"
    WriteRegDWORD HKCU "${ARP}" "MenuOwned" 1
  menuDone:
  ${If} $WantDesktop == ${BST_CHECKED}
    IfFileExists "$DESKTOP\${LNK}" desktopDone
      CreateShortcut "$DESKTOP\${LNK}" "$INSTDIR\CleanC.exe"
      WriteRegDWORD HKCU "${ARP}" "DesktopOwned" 1
    desktopDone:
  ${Else}
    ReadRegDWORD $0 HKCU "${ARP}" "DesktopOwned"
    ${If} $0 == 1
      Delete "$DESKTOP\${LNK}"
      WriteRegDWORD HKCU "${ARP}" "DesktopOwned" 0
    ${EndIf}
  ${EndIf}
  WriteRegDWORD HKCU "${ARP}" "Desktop" $WantDesktop
  Goto done
  failed:
    MessageBox MB_ICONSTOP|MB_OK "安装失败。请关闭 CleanC，并确认对该文件夹有写入权限。" /SD IDOK
    SetErrorLevel 3
    Abort
  done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
  ${If} $0 != $INSTDIR
    MessageBox MB_ICONSTOP|MB_OK "安装位置和登记不一致，已停止卸载。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  ClearErrors
  Delete "$INSTDIR\CleanC.exe"
  IfFileExists "$INSTDIR\CleanC.exe" 0 remove
    MessageBox MB_ICONSTOP|MB_OK "请先退出 CleanC，再运行卸载程序。" /SD IDOK
    SetErrorLevel 2
    Abort
  remove:
  ReadRegDWORD $0 HKCU "${ARP}" "DesktopOwned"
  ${If} $0 == 1
    Delete "$DESKTOP\${LNK}"
  ${EndIf}
  ReadRegDWORD $0 HKCU "${ARP}" "MenuOwned"
  ${If} $0 == 1
    Delete "$SMPROGRAMS\${LNK}"
  ${EndIf}
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\THIRD-PARTY-NOTICES.txt"
  Delete "$LOCALAPPDATA\CleanC\volume.idx"
  Delete "$LOCALAPPDATA\CleanC\ntfs.idx"
  Delete "$INSTDIR\CleanC.log"
  Delete "$INSTDIR\Uninstall-CleanC.exe"
  DeleteRegKey HKCU "${ARP}"
  RMDir "$INSTDIR"
SectionEnd
