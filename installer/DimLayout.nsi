; DimLayout 安裝程式。由 dist.proj 的 Installer 目標呼叫, 需要 NSIS 3
; 必要參數: /DVERSION=1.0.0 /DDIST=<dist 資料夾>
Unicode true
!ifndef VERSION
  !error "請透過 dotnet build dist.proj -t:Installer 編譯"
!endif
!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"

; 固定安裝到 AutoCAD 的使用者外掛資料夾。解除安裝時也只刪除這個寫死的路徑
!define BUNDLE "$APPDATA\Autodesk\ApplicationPlugins\DimLayout.bundle"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DimLayout"

Name "DimLayout ${VERSION}"
OutFile "${DIST}/DimLayout-Setup-${VERSION}.exe"
InstallDir "${BUNDLE}"
RequestExecutionLevel user      ; 只安裝給目前使用者, 不需要系統管理員, 自動更新也才有寫入權限
SetCompressor /SOLID lzma
ShowInstDetails nevershow
ShowUninstDetails nevershow

VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1033 "ProductName" "DimLayout"
VIAddVersionKey /LANG=1033 "FileDescription" "DimLayout for AutoCAD Setup"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "LegalCopyright" ""

!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "$(T_WELCOME)"
!define MUI_FINISHPAGE_TEXT "$(T_FINISH)"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; 依 Windows 介面語言自動選擇, 其他語言使用英文
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "TradChinese"
!insertmacro MUI_LANGUAGE "SimpChinese"

LangString T_WELCOME ${LANG_ENGLISH} "This installs DimLayout for AutoCAD 2024 to 2027 for the current Windows user.$\r$\n$\r$\nPlease close AutoCAD, then click Install."
LangString T_WELCOME ${LANG_TRADCHINESE} "將為目前的 Windows 使用者安裝 DimLayout, 適用於 AutoCAD 2024 到 2027。$\r$\n$\r$\n請先關閉 AutoCAD, 再按「安裝」。"
LangString T_WELCOME ${LANG_SIMPCHINESE} "将为当前 Windows 用户安装 DimLayout, 适用于 AutoCAD 2024 到 2027。$\r$\n$\r$\n请先关闭 AutoCAD, 再点击“安装”。"
LangString T_FINISH ${LANG_ENGLISH} "Start AutoCAD and open the DimLayout tab on the ribbon.$\r$\n$\r$\nIf AutoCAD asks whether to load DimLayout.dll, choose to load it."
LangString T_FINISH ${LANG_TRADCHINESE} "請啟動 AutoCAD, 開啟功能區的「標註排版」索引標籤。$\r$\n$\r$\n如果 AutoCAD 詢問是否載入 DimLayout.dll, 請選擇載入。"
LangString T_FINISH ${LANG_SIMPCHINESE} "请启动 AutoCAD, 打开功能区的“标注排版”选项卡。$\r$\n$\r$\n如果 AutoCAD 询问是否加载 DimLayout.dll, 请选择加载。"
LangString T_RUNNING ${LANG_ENGLISH} "AutoCAD is running. Save your work, close AutoCAD, then click Retry."
LangString T_RUNNING ${LANG_TRADCHINESE} "AutoCAD 正在執行。請儲存圖面並關閉 AutoCAD, 再按「重試」。"
LangString T_RUNNING ${LANG_SIMPCHINESE} "AutoCAD 正在运行。请保存图纸并关闭 AutoCAD, 再点击“重试”。"
LangString T_NOCAD ${LANG_ENGLISH} "AutoCAD 2024 to 2027 was not found on this computer. Install anyway?"
LangString T_NOCAD ${LANG_TRADCHINESE} "這台電腦上找不到 AutoCAD 2024 到 2027。仍要安裝嗎?"
LangString T_NOCAD ${LANG_SIMPCHINESE} "这台电脑上找不到 AutoCAD 2024 到 2027。仍要安装吗?"
LangString T_FAILED ${LANG_ENGLISH} "Some files could not be written. Close AutoCAD and run Setup again."
LangString T_FAILED ${LANG_TRADCHINESE} "部分檔案無法寫入。請關閉 AutoCAD 後重新執行安裝程式。"
LangString T_FAILED ${LANG_SIMPCHINESE} "部分文件无法写入。请关闭 AutoCAD 后重新运行安装程序。"

; 正在執行的 AutoCAD 會佔用 DLL。絕不強制關閉, 只請使用者自行關閉
!macro CHECK_ACAD UN
Function ${UN}CheckAcad
  retry:
  nsExec::ExecToStack '"$SYSDIR\cmd.exe" /c tasklist /FI "IMAGENAME eq acad.exe" /NH | findstr /I "acad.exe"'
  Pop $0
  Pop $1
  ${If} $0 == "0"
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(T_RUNNING)" /SD IDCANCEL IDRETRY retry
    SetErrorLevel 2
    Quit
  ${EndIf}
FunctionEnd
!macroend
!insertmacro CHECK_ACAD ""
!insertmacro CHECK_ACAD "un."

Function .onInit
  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
  EnumRegKey $0 HKLM "Software\Autodesk\AutoCAD\R24.3" 0
  EnumRegKey $1 HKLM "Software\Autodesk\AutoCAD\R25.0" 0
  EnumRegKey $2 HKLM "Software\Autodesk\AutoCAD\R25.1" 0
  EnumRegKey $3 HKLM "Software\Autodesk\AutoCAD\R26.0" 0
  ${If} "$0$1$2$3" == ""
    MessageBox MB_YESNO|MB_ICONQUESTION "$(T_NOCAD)" /SD IDYES IDYES go
    Abort
  ${EndIf}
  go:
FunctionEnd

Section "DimLayout"
  Call CheckAcad
  SetShellVarContext current
  SetOverwrite try
  ClearErrors
  SetOutPath "${BUNDLE}\Contents\${VERSION}\net48"
  File "${DIST}\DimLayout.bundle\Contents\${VERSION}\net48\DimLayout.dll"
  SetOutPath "${BUNDLE}\Contents\${VERSION}\net8.0-windows"
  File "${DIST}\DimLayout.bundle\Contents\${VERSION}\net8.0-windows\DimLayout.dll"
  SetOutPath "${BUNDLE}\Contents\${VERSION}\net10.0-windows"
  File "${DIST}\DimLayout.bundle\Contents\${VERSION}\net10.0-windows\DimLayout.dll"
  ; 最後才寫入 PackageContents.xml, 中途失敗時舊版本仍可使用
  ${IfNot} ${Errors}
    SetOutPath "${BUNDLE}"
    File "${DIST}\DimLayout.bundle\PackageContents.xml"
    WriteUninstaller "${BUNDLE}\uninstall.exe"
  ${EndIf}
  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONSTOP "$(T_FAILED)" /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  ; 不寫 DisplayVersion: 自動更新後版本會改變
  WriteRegStr HKCU "${UNKEY}" "DisplayName" "DimLayout for AutoCAD"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "DimLayout"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "${BUNDLE}"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"${BUNDLE}\uninstall.exe"'
  WriteRegStr HKCU "${UNKEY}" "QuietUninstallString" '"${BUNDLE}\uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
SectionEnd

Function un.onInit
  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
FunctionEnd

Section "Uninstall"
  Call un.CheckAcad
  SetShellVarContext current
  SetOutPath "$TEMP"
  ; 刪除整個 bundle, 包括自動更新加入的版本; %AppData%\DimLayout 中的設定保留
  RMDir /r "${BUNDLE}"
  DeleteRegKey HKCU "${UNKEY}"
SectionEnd
