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

!if "${ARCH}" == "x86"
  !define APP "MyDBConsole Lite (x86)"
  !define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MyDBConsoleLite-x86"
  !define REG_VIEW 32
!else
  !define APP "MyDBConsole Lite"
  !define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MyDBConsoleLite"
  !define REG_VIEW 64
!endif
!define EXE "MyDBConsoleLite.exe"
!define APP_DIR "$LOCALAPPDATA\Programs\${APP}"
Name "${APP}"
OutFile "${OUTPUT}"
InstallDir "${APP_DIR}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "MyDBConsole Lite Setup (${ARCH})"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "© ${APP}"

!define MUI_ICON "Windows/App.ico"
!define MUI_UNICON "Windows/App.ico"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"

!if "${ARCH}" == "x86"
  LangString Unsupported ${LANG_ENGLISH} "This version requires Windows 10 or later."
  LangString Unsupported ${LANG_SIMPCHINESE} "此版本需要 Windows 10 或更高版本。"
  LangString OtherArch ${LANG_ENGLISH} "Please uninstall MyDBConsole Lite (x64) before installing the 32-bit version. Your connections and saved queries will be kept."
  LangString OtherArch ${LANG_SIMPCHINESE} "请先卸载已安装的 64 位 MyDBConsole Lite，再安装 32 位版本。连接和已保存的查询会保留。"
!else
  LangString Unsupported ${LANG_ENGLISH} "This version requires 64-bit Windows 10 or later."
  LangString Unsupported ${LANG_SIMPCHINESE} "此版本需要 64 位 Windows 10 或更高版本。"
!endif
LangString CloseApp ${LANG_ENGLISH} "Close ${APP} and click Retry to continue."
LangString CloseApp ${LANG_SIMPCHINESE} "请关闭 ${APP}，然后单击“重试”继续。"
LangString InvalidPath ${LANG_ENGLISH} "Cannot verify the installation folder. Please reinstall ${APP} in its original location."
LangString InvalidPath ${LANG_SIMPCHINESE} "无法验证安装目录，请在原位置重新安装 ${APP}。"

; Do not follow directory junctions into unrelated folders.
!macro CheckDirectory Directory
  System::Call 'kernel32::GetFileAttributesW(w "${Directory}") i.r0'
  ${If} $0 != -1
  ${AndIf} $0 & 0x400
    MessageBox MB_OK|MB_ICONSTOP "$(InvalidPath)" /SD IDOK
    Abort
  ${EndIf}
!macroend

; Check write access before changing any files in an existing installation.
!macro CheckInstallation
  SetShellVarContext current
  SetRegView ${REG_VIEW}
  ${If} $LOCALAPPDATA == ""
  ${OrIf} $INSTDIR != "${APP_DIR}"
    MessageBox MB_OK|MB_ICONSTOP "$(InvalidPath)" /SD IDOK
    Abort
  ${EndIf}
  !include "${STAGE}/folders.nsh"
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
!if "${ARCH}" == "x86"
  ${If} ${RunningX64}
  ${AndIf} ${FileExists} "$LOCALAPPDATA\Programs\MyDBConsole Lite\${EXE}"
    MessageBox MB_OK|MB_ICONSTOP "$(OtherArch)" /SD IDOK
    Abort
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
!else
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
!endif
    MessageBox MB_OK|MB_ICONSTOP "$(Unsupported)" /SD IDOK
    Abort
  ${EndIf}
  !insertmacro CheckInstallation
FunctionEnd

Function un.onInit
  !insertmacro CheckInstallation
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 != $INSTDIR
    MessageBox MB_OK|MB_ICONSTOP "$(InvalidPath)" /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Section
  !include "${STAGE}/install.nsh"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}"
  CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}"

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  SectionGetSize 0 $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
SectionEnd

Section "Uninstall"
  ; Only remove published files and empty folders. Keep all user data.
  SetOutPath "$TEMP"
  !include "${STAGE}/uninstall.nsh"
  Delete "$SMPROGRAMS\${APP}.lnk"
  Delete "$DESKTOP\${APP}.lnk"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
