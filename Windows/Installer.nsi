Unicode true
RequestExecutionLevel user
ManifestDPIAware true
AllowSkipFiles off
SetCompressor /SOLID lzma
!ifdef SIGN_UNINSTALLER
  !uninstfinalize 'pwsh -NoProfile -File "Windows/sign.ps1" "%1"' = 0
!endif

!include MUI2.nsh
!include WinVer.nsh
!include x64.nsh
!include FileFunc.nsh
!include nsDialogs.nsh

!define APPS "Software\Microsoft\Windows\CurrentVersion\Uninstall"
!if "${ARCH}" == "x86"
  !define APP "MyDBConsole Lite (x86)"
  !define UNINSTALL_KEY "${APPS}\MyDBConsoleLite-x86"
  !define REG_VIEW 32
!else
  !define APP "MyDBConsole Lite"
  !define UNINSTALL_KEY "${APPS}\MyDBConsoleLite"
  !define REG_VIEW 64
!endif
!define EXE "MyDBConsoleLite.exe"
!define APP_DIR "$LOCALAPPDATA\Programs\${APP}"
!define MENU "$SMPROGRAMS\${APP}"
!define DESKTOP_LINK "$DESKTOP\${APP}.lnk"
!define DATA_DIR "$LOCALAPPDATA\MyDBConsoleLite"
!define WORKSPACE "${DATA_DIR}\workspace.json"

Name "${APP}"
OutFile "${OUTPUT}"
InstallDir "${APP_DIR}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "MyDBConsole Lite Setup (${ARCH})"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "© ${APP}"

Var PreviousDir
Var DesktopShortcut
Var OptionBox
Var RemoveWorkspace

!define MUI_ICON "Windows/App.ico"
!define MUI_UNICON "Windows/App.ico"
!define MUI_DIRECTORYPAGE_TEXT_TOP "$(ChoosePath)"
!define MUI_PAGE_CUSTOMFUNCTION_PRE DirectoryPre
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ValidateDestination
!insertmacro MUI_PAGE_DIRECTORY
Page custom OptionsPage OptionsLeave
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!insertmacro MUI_PAGE_FINISH
UninstPage custom un.OptionsPage un.OptionsLeave
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"

!if "${ARCH}" == "x86"
  LangString Unsupported ${LANG_ENGLISH} "This version requires Windows 10 or later."
  LangString Unsupported ${LANG_SIMPCHINESE} "此版本需要 Windows 10 或更高版本。"
  LangString OtherArch ${LANG_ENGLISH} "Please uninstall MyDBConsole Lite (x64) before installing the 32-bit version. Keep your settings during uninstall."
  LangString OtherArch ${LANG_SIMPCHINESE} "请先卸载已安装的 64 位 MyDBConsole Lite，再安装 32 位版本。卸载时请保留个人配置。"
!else
  LangString Unsupported ${LANG_ENGLISH} "This version requires 64-bit Windows 10 or later."
  LangString Unsupported ${LANG_SIMPCHINESE} "此版本需要 64 位 Windows 10 或更高版本。"
!endif
LangString CloseApp ${LANG_ENGLISH} "Close ${APP} and click Retry to continue."
LangString CloseApp ${LANG_SIMPCHINESE} "请关闭 ${APP}，然后单击“重试”继续。"
LangString ChoosePath ${LANG_ENGLISH} "Choose a new or empty folder on a local drive. You can change the location using Browse."
LangString ChoosePath ${LANG_SIMPCHINESE} "请选择本机磁盘上的新文件夹或空文件夹。点击“浏览”可改装到 D 盘等其他位置。"
LangString InvalidPath ${LANG_ENGLISH} "Choose a writable local folder. Drive roots, links and paths that are too long are not supported."
LangString InvalidPath ${LANG_SIMPCHINESE} "请选择可写入的本地目录。不能使用盘符根目录、链接目录或过长路径。"
LangString NotEmpty ${LANG_ENGLISH} "This folder contains other files. Choose a new or empty folder for ${APP}."
LangString NotEmpty ${LANG_SIMPCHINESE} "此目录已有其他文件。请为 ${APP} 选择新目录或空目录。"
LangString WrongLocation ${LANG_ENGLISH} "The installed copy could not be verified. Run the uninstaller in the original installation folder."
LangString WrongLocation ${LANG_SIMPCHINESE} "无法核实已安装的版本。请从原安装目录运行卸载程序。"
LangString SetupTitle ${LANG_ENGLISH} "Install ${APP} ${VERSION}"
LangString SetupTitle ${LANG_SIMPCHINESE} "安装 ${APP} ${VERSION}"
LangString SetupHint ${LANG_ENGLISH} "Check the destination and choose your shortcuts."
LangString SetupHint ${LANG_SIMPCHINESE} "确认安装位置并选择快捷方式。"
LangString UpgradeHint ${LANG_ENGLISH} "Update in place and keep your settings. To move the app, uninstall it first and keep your settings."
LangString UpgradeHint ${LANG_SIMPCHINESE} "将在原目录升级并保留个人配置。如需更换目录，请先卸载并保留配置，再重新安装。"
LangString Folder ${LANG_ENGLISH} "Installation folder"
LangString Folder ${LANG_SIMPCHINESE} "安装位置"
LangString DesktopOption ${LANG_ENGLISH} "Create a desktop shortcut"
LangString DesktopOption ${LANG_SIMPCHINESE} "创建桌面快捷方式"
LangString MenuHint ${LANG_ENGLISH} "The Start menu will include shortcuts to open and uninstall ${APP}."
LangString MenuHint ${LANG_SIMPCHINESE} "开始菜单中将添加启动和卸载 ${APP} 的快捷方式。"
LangString UninstallTitle ${LANG_ENGLISH} "Uninstall ${APP}"
LangString UninstallTitle ${LANG_SIMPCHINESE} "卸载 ${APP}"
LangString UninstallHint ${LANG_ENGLISH} "Personal settings are kept by default."
LangString UninstallHint ${LANG_SIMPCHINESE} "默认保留个人配置，下次安装后可以继续使用。"
LangString RemoveOption ${LANG_ENGLISH} "Also delete this user's personal settings"
LangString RemoveOption ${LANG_SIMPCHINESE} "同时清除当前用户的个人配置"
LangString RemoveDetails ${LANG_ENGLISH} "This removes connections, saved passwords, saved queries and favorites shared by the 32-bit, 64-bit and portable versions. Database files and external SQL files are kept."
LangString RemoveDetails ${LANG_SIMPCHINESE} "清除后，32 位、64 位和免安装版共用的连接、已保存密码、查询和收藏都会被删除。数据库文件和另存的 SQL 文件会保留。"
LangString ConfirmRemoval ${LANG_ENGLISH} "Permanently delete the settings shared by all versions? Close any other copies first. This cannot be undone."
LangString ConfirmRemoval ${LANG_SIMPCHINESE} "确定永久删除所有版本共用的个人配置吗？请先关闭其他版本。此操作无法撤销。"
LangString CleanupFailed ${LANG_ENGLISH} "Could not remove all settings. Close other copies and check ${DATA_DIR}."
LangString CleanupFailed ${LANG_SIMPCHINESE} "个人配置未完全清除。请关闭其他版本并检查 ${DATA_DIR}。"

LangString SetupBusy ${LANG_ENGLISH} "Close the other MyDBConsole Lite installer or uninstaller and try again."
LangString SetupBusy ${LANG_SIMPCHINESE} "请关闭其他 MyDBConsole Lite 安装或卸载向导后重试。"
LangString PageError ${LANG_ENGLISH} "Could not show the confirmation page. No changes were made."
LangString PageError ${LANG_SIMPCHINESE} "无法显示确认页面，已退出，未进行更改。"

; Keep the handle open for the life of the wizard so two installs cannot
; register different locations for one copy of the application.
!macro BeginSetup
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\MyDBConsoleLite.Setup") p.r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    MessageBox MB_OK|MB_ICONSTOP "$(SetupBusy)" /SD IDOK
    Abort
  ${EndIf}
!macroend

!macro StopWith Reason
  MessageBox MB_OK|MB_ICONSTOP "$(${Reason})" /SD IDOK
  Abort
!macroend

; Do not follow directory junctions into unrelated folders.
!macro CheckDirectory Directory
  System::Call 'kernel32::GetFileAttributesW(w "${Directory}") i.r0'
  ${If} $0 != -1
    IntOp $0 $0 & 0x410
    ${If} $0 != 16
      !insertmacro StopWith InvalidPath
    ${EndIf}
  ${EndIf}
!macroend

; Run again in the section itself. Silent setup skips all wizard callbacks.
!macro CheckInstallation
  SetShellVarContext current
  SetRegView ${REG_VIEW}
  StrCpy $1 $INSTDIR 2 1
  StrLen $2 $INSTDIR
  ; Resolve the path syntactically, including folders that do not exist yet.
  System::Call 'kernel32::GetFullPathNameW(w "$INSTDIR", i ${NSIS_MAX_STRLEN}, w .r3, p 0) i.r0'
  ${If} $LOCALAPPDATA == ""
  ${OrIf} $1 != ":\"
  ${OrIf} $2 <= 3
  ${OrIf} $2 > ${MAX_DIR}
  ${OrIf} $0 != $2
  ${OrIf} $3 != $INSTDIR
    !insertmacro StopWith InvalidPath
  ${EndIf}
  StrCpy $1 $INSTDIR 3
  System::Call 'kernel32::GetDriveTypeW(w r1) i.r0'
  ${If} $0 != 2
  ${AndIf} $0 != 3
    !insertmacro StopWith InvalidPath
  ${EndIf}
  StrCpy $1 $INSTDIR
  ${Do}
    !insertmacro CheckDirectory "$1"
    ${GetParent} "$1" $1
    StrLen $2 $1
  ${LoopWhile} $2 > 2
  !include "${FOLDERS_SCRIPT}"
  !insertmacro CheckDirectory "${MENU}"
!macroend

!macro CheckClosed
  retry:
  IfFileExists "$INSTDIR\${EXE}" 0 done
  System::Call 'kernel32::CreateFileW(w "$INSTDIR\${EXE}", i 0x40000000, i 0, p 0, i 3, i 0, p 0) p.r0'
  ${If} $0 == -1
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(CloseApp)" /SD IDCANCEL IDRETRY retry
    Abort
  ${EndIf}
  System::Call 'kernel32::CloseHandle(p r0)'
  done:
!macroend

Function .onInit
  !insertmacro BeginSetup
  SetShellVarContext current
!if "${ARCH}" == "x86"
  ${IfNot} ${AtLeastWin10}
!else
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
!endif
    !insertmacro StopWith Unsupported
  ${EndIf}
  SetRegView ${REG_VIEW}
  ReadRegStr $PreviousDir HKCU "${UNINSTALL_KEY}" "InstallLocation"
  StrCpy $DesktopShortcut ${BST_CHECKED}
  ${If} $PreviousDir != ""
    ${If} ${FileExists} "$PreviousDir\${EXE}"
    ${AndIf} ${FileExists} "$PreviousDir\Uninstall.exe"
      ${If} $INSTDIR != "${APP_DIR}"
      ${AndIf} $INSTDIR != $PreviousDir
        !insertmacro StopWith WrongLocation
      ${EndIf}
      StrCpy $INSTDIR $PreviousDir
      ${IfNot} ${FileExists} "${DESKTOP_LINK}"
        StrCpy $DesktopShortcut ${BST_UNCHECKED}
      ${EndIf}
    ${Else}
      StrCpy $PreviousDir ""
    ${EndIf}
  ${EndIf}
!if "${ARCH}" == "x86"
  ${If} ${RunningX64}
  ${AndIf} $PreviousDir == ""
    SetRegView 64
    ReadRegStr $0 HKCU "${APPS}\MyDBConsoleLite" "InstallLocation"
    ${If} $0 == ""
      StrCpy $0 "$LOCALAPPDATA\Programs\MyDBConsole Lite"
    ${EndIf}
    ${If} ${FileExists} "$0\${EXE}"
      !insertmacro StopWith OtherArch
    ${EndIf}
  ${EndIf}
  SetRegView ${REG_VIEW}
!endif
FunctionEnd

Function DirectoryPre
  ${If} $PreviousDir != ""
    Abort
  ${EndIf}
FunctionEnd

Function ValidateDestination
  !insertmacro CheckInstallation
  ${If} $PreviousDir != ""
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    ${If} $0 != $INSTDIR
    ${OrIf} $PreviousDir != $INSTDIR
    ${OrIfNot} ${FileExists} "$INSTDIR\${EXE}"
    ${OrIfNot} ${FileExists} "$INSTDIR\Uninstall.exe"
      !insertmacro StopWith WrongLocation
    ${EndIf}
  ${Else}
    System::Call 'kernel32::GetFileAttributesW(w "$INSTDIR") i.r0'
    ${If} $0 != -1
      System::Call 'shlwapi::PathIsDirectoryEmptyW(w "$INSTDIR") i.r0'
      ${If} $0 == 0
        !insertmacro StopWith NotEmpty
      ${EndIf}
    ${EndIf}
  ${EndIf}
FunctionEnd

!macro LocationSummary
  nsDialogs::Create 1018
  Pop $0
  ${If} $0 == error
    MessageBox MB_OK|MB_ICONSTOP "$(PageError)" /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  ${NSD_CreateLabel} 0 0 100% 12u "$(Folder)"
  Pop $0
  ${NSD_CreateText} 0 14u 100% 15u "$INSTDIR"
  Pop $0
  SendMessage $0 ${EM_SETREADONLY} 1 0
!macroend

Function OptionsPage
  !insertmacro MUI_HEADER_TEXT "$(SetupTitle)" "$(SetupHint)"
  !insertmacro LocationSummary
  ${NSD_CreateCheckbox} 0 39u 100% 15u "$(DesktopOption)"
  Pop $OptionBox
  ${NSD_SetState} $OptionBox $DesktopShortcut
  ${NSD_CreateLabel} 0 61u 100% 26u "$(MenuHint)"
  Pop $0
  ${If} $PreviousDir != ""
    ${NSD_CreateLabel} 0 91u 100% 38u "$(UpgradeHint)"
    Pop $0
  ${EndIf}
  nsDialogs::Show
FunctionEnd

Function OptionsLeave
  ${NSD_GetState} $OptionBox $DesktopShortcut
FunctionEnd

Section
  Call ValidateDestination
  !insertmacro CheckClosed
  ClearErrors
  CreateDirectory "$INSTDIR"
  GetTempFileName $0 "$INSTDIR"
  ${If} ${Errors}
    !insertmacro StopWith InvalidPath
  ${EndIf}
  Delete "$0"
  !include "${INSTALL_SCRIPT}"
  SetOutPath "$INSTDIR"
  ClearErrors
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} ${Errors}
    !insertmacro StopWith InvalidPath
  ${EndIf}
  CreateDirectory "${MENU}"
  CreateShortcut "${MENU}\${APP}.lnk" "$INSTDIR\${EXE}"
  CreateShortcut "${MENU}\$(UninstallTitle).lnk" "$INSTDIR\Uninstall.exe"
  ; Earlier releases put the app shortcut directly under Programs.
  ${If} $PreviousDir != ""
    Delete "$SMPROGRAMS\${APP}.lnk"
  ${EndIf}
  ${If} $DesktopShortcut == ${BST_CHECKED}
    CreateShortcut "${DESKTOP_LINK}" "$INSTDIR\${EXE}"
  ${ElseIf} $PreviousDir != ""
    Delete "${DESKTOP_LINK}"
  ${EndIf}

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "DesktopShortcut" $DesktopShortcut
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  SectionGetSize 0 $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
SectionEnd

Function un.Validate
  !insertmacro CheckInstallation
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 != $INSTDIR
    !insertmacro StopWith WrongLocation
  ${EndIf}
  !insertmacro CheckClosed
FunctionEnd

Function un.onInit
  !insertmacro BeginSetup
  StrCpy $RemoveWorkspace ${BST_UNCHECKED}
  Call un.Validate
FunctionEnd

Function un.OptionsPage
  !insertmacro MUI_HEADER_TEXT "$(UninstallTitle)" "$(UninstallHint)"
  !insertmacro LocationSummary
  ${NSD_CreateCheckbox} 0 39u 100% 15u "$(RemoveOption)"
  Pop $OptionBox
  ${NSD_Uncheck} $OptionBox
  ${NSD_CreateLabel} 0 62u 100% 65u "$(RemoveDetails)"
  Pop $0
  nsDialogs::Show
FunctionEnd

Function un.OptionsLeave
  ${NSD_GetState} $OptionBox $RemoveWorkspace
  ${If} $RemoveWorkspace == ${BST_CHECKED}
    MessageBox MB_YESNO|MB_DEFBUTTON2|MB_ICONEXCLAMATION "$(ConfirmRemoval)" /SD IDNO IDYES confirmed
    StrCpy $RemoveWorkspace ${BST_UNCHECKED}
    ${NSD_Uncheck} $OptionBox
    Abort
  ${EndIf}
  confirmed:
FunctionEnd

Function un.ClearWorkspace
  ; LocalStore takes this same exclusive lock while replacing workspace.json.
  System::Call 'kernel32::GetFileAttributesW(w "${DATA_DIR}") i.r0 ?e'
  Pop $1
  ${If} $0 == -1
    ${If} $1 == 2
    ${OrIf} $1 == 3
      Return
    ${EndIf}
    Goto failed
  ${EndIf}
  ${If} $0 & 0x400
    Goto failed
  ${EndIf}
  System::Call 'kernel32::CreateFileW(w "${WORKSPACE}.lock", i 0x40000000, i 0, p 0, i 4, i 0x00200000, p 0) p.r0'
  ${If} $0 == -1
    Goto failed
  ${EndIf}
  ClearErrors
  Delete "${WORKSPACE}"
  ${If} ${Errors}
    System::Call 'kernel32::CloseHandle(p r0)'
    Goto failed
  ${EndIf}
  System::Call 'kernel32::CloseHandle(p r0)'
  ClearErrors
  Delete "${WORKSPACE}.lock"
  IfErrors failed
  RMDir "${DATA_DIR}"
  Return
  failed:
    MessageBox MB_OK|MB_ICONEXCLAMATION "$(CleanupFailed)" /SD IDOK
FunctionEnd

Section "Uninstall"
  Call un.Validate
  SetOutPath "$TEMP"
  !include "${UNINSTALL_SCRIPT}"
  Delete "${MENU}\${APP}.lnk"
  Delete "${MENU}\Uninstall ${APP}.lnk"
  Delete "${MENU}\卸载 ${APP}.lnk"
  RMDir "${MENU}"
  ReadRegDWORD $0 HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
  ${If} $0 == ${BST_CHECKED}
    Delete "${DESKTOP_LINK}"
  ${EndIf}
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  ${IfNot} ${Silent}
  ${AndIf} $RemoveWorkspace == ${BST_CHECKED}
    Call un.ClearWorkspace
  ${EndIf}
SectionEnd
