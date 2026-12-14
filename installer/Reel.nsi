; Build via Build-Installer.ps1. The input folder contains only the release allowlist.
Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
AllowSkipFiles off
Name "Reel"
Caption "Reel Setup"
BrandingText "Reel  ${VERSION}   /   Windows x64"
OutFile "${SETUPFILE}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Reel"
VIAddVersionKey "CompanyName" "BOBWORKS-XR"
VIAddVersionKey "LegalCopyright" "Copyright 2026 BOBWORKS-XR and Reel contributors"
VIAddVersionKey "FileDescription" "Reel media player setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"

!include "MUI2.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "nsDialogs.nsh"
!include "FileFunc.nsh"
!include "Win\COM.nsh"
!define MUI_ICON "..\Reel\Art\Reel.ico"
!define MUI_UNICON "..\Reel\Art\Reel.ico"
!define MUI_ABORTWARNING
!define MUI_UNABORTWARNING
!define MUI_FONT "Segoe UI"
!define MUI_FONTSIZE 9
!define INSTALLROOT "$LOCALAPPDATA\Programs\Reel"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\BOBWORKS-XR.Reel"
!define CLASSES "Software\Classes"
!define CAPS "Software\BOBWORKS-XR\Reel\Capabilities"
!define EXEKEY "${CLASSES}\Applications\Reel.exe"
!define LINKS "Software\RegisteredApplications"
!define COMMAND '"$INSTDIR\Reel.exe" "%1"'

Var DesktopBox
Var DefaultBox
Var WantDesktop
Var Defaults
Var LaunchBox
Var Logo
Var Heading
Var Mode
Var SettingsUri
Var LockHandle
Var RegisterExe

Page custom Options OptionsLeave
!insertmacro MUI_PAGE_INSTFILES
Page custom Complete CompleteLeave
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro StopSetup reason
    MessageBox MB_OK|MB_ICONEXCLAMATION "${reason}" /SD IDOK
    SetErrorLevel 1
    Abort
!macroend

!macro Initialize
    SetShellVarContext current
    SetRegView 64
    System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\BOBWORKSXR.Reel.Setup") p .r0 ?e'
    Pop $1
    StrCpy $LockHandle $0
    ${If} $1 == 183
    ${OrIf} $0 == 0
        !insertmacro StopSetup "Another Reel setup is running. Please wait for it to finish."
    ${EndIf}
!macroend

!macro CheckRunning
    ${If} ${FileExists} "$INSTDIR\Reel.exe"
        System::Call 'kernel32::CreateFileW(w "$INSTDIR\Reel.exe", i 0x40000000, i 7, p 0, i 3, i 0, p 0) p .r0'
        ${If} $0 == -1
            !insertmacro StopSetup "Close the installed copy of Reel and run setup again."
        ${EndIf}
        System::Call 'kernel32::CloseHandle(p r0)'
    ${EndIf}
!macroend

; Never overwrite somebody else's shortcut or remove a shortcut they've retargeted.
!macro RemoveOurShortcut link
    ${If} ${FileExists} "${link}"
        !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
        ${If} $0 P<> 0
            ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
            ${If} $1 P<> 0
                ${IPersistFile::Load} $1 '("${link}",0).r2'
                ${If} $2 == 0
                    ${IShellLink::GetPath} $0 '(.r3,${NSIS_MAX_STRLEN},0,4).r2'
                    ${If} $2 == 0
                    ${AndIf} $3 == "$INSTDIR\Reel.exe"
                        Delete "${link}"
                    ${EndIf}
                ${EndIf}
                ${IUnknown::Release} $1 ""
            ${EndIf}
            ${IUnknown::Release} $0 ""
        ${EndIf}
    ${EndIf}
!macroend

Function .onInit
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastWin10}
        !insertmacro StopSetup "Reel requires 64-bit Windows 10 or later."
    ${EndIf}
    !insertmacro Initialize
    StrCpy $INSTDIR "${INSTALLROOT}"
    StrCpy $Mode "Install"
    StrCpy $Defaults 0
    StrCpy $WantDesktop 0
    StrCpy $RegisterExe 1
    ReadRegStr $0 HKCU "${EXEKEY}\shell\open\command" ""
    ${If} $0 != ""
    ${AndIf} $0 != '${COMMAND}'
        StrCpy $RegisterExe 0
    ${EndIf}
    ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
    ReadRegStr $1 HKCU "${LINKS}" "Reel"
    ${If} $0 == "$INSTDIR"
    ${AndIf} $1 == "${CAPS}"
        StrCpy $Mode "Reinstall"
        ReadRegDWORD $WantDesktop HKCU "${ARP}" "DesktopShortcut"
    ${ElseIf} $0 != ""
    ${OrIf} $1 != ""
    ${OrIf} ${FileExists} "$INSTDIR\*"
        !insertmacro StopSetup "The Reel folder or registration is already in use. Setup has left your files alone."
    ${EndIf}
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/Desktop" $1
    ${IfNot} ${Errors}
        StrCpy $WantDesktop 1
    ${EndIf}
    StrCpy $SettingsUri "ms-settings:defaultapps"
    ${If} ${AtLeastWin11}
        StrCpy $SettingsUri "ms-settings:defaultapps?registeredAppUser=Reel"
    ${EndIf}
    !insertmacro CheckRunning
FunctionEnd

Function Options
    !insertmacro MUI_HEADER_TEXT "$Mode Reel" "A free media player for your Windows account."
    nsDialogs::Create 1018
    Pop $0
    ${NSD_CreateIcon} 0 2u 24u 24u ""
    Pop $0
    ${NSD_SetIconFromInstaller} $0 $Logo
    ${NSD_CreateLabel} 32u 1u 262u 15u "Reel  ${VERSION}"
    Pop $0
    CreateFont $Heading "Segoe UI" 11 600
    SendMessage $0 ${WM_SETFONT} $Heading 1
    ${NSD_CreateLabel} 32u 18u 266u 21u "Includes the playback libraries and a Start menu shortcut."
    Pop $0
    ${NSD_CreateCheckbox} 0 44u 295u 13u "Create a &desktop shortcut"
    Pop $DesktopBox
    ${NSD_SetState} $DesktopBox $WantDesktop
    ${NSD_CreateCheckbox} 0 63u 295u 13u "Make Reel my default &media player"
    Pop $DefaultBox
    ${NSD_CreateLabel} 12u 79u 281u 25u "After setup, choose the audio and video file types you want Reel to open in Windows Settings."
    Pop $0
    SetCtlColors $0 495463 transparent
    ${NSD_CreateLabel} 0 110u 295u 11u "Install location"
    Pop $0
    ${NSD_CreateLabel} 0 123u 295u 16u "$INSTDIR"
    Pop $0
    SetCtlColors $0 495463 transparent
    GetDlgItem $0 $HWNDPARENT 1
    SendMessage $0 ${WM_SETTEXT} 0 "STR:$Mode"
    nsDialogs::Show
    ${NSD_FreeIcon} $Logo
FunctionEnd

Function OptionsLeave
    ${NSD_GetState} $DesktopBox $WantDesktop
    ${NSD_GetState} $DefaultBox $Defaults
FunctionEnd

Function Complete
    !insertmacro MUI_HEADER_TEXT "Reel is installed" "You can open Reel from the Start menu."
    nsDialogs::Create 1018
    Pop $0
    GetDlgItem $0 $HWNDPARENT 2
    EnableWindow $0 0
    GetDlgItem $0 $HWNDPARENT 1
    ${If} $Defaults == 1
        SendMessage $0 ${WM_SETTEXT} 0 "STR:Settings"
        ${NSD_CreateLabel} 0 4u 295u 42u "Select Settings to open Default apps. Choose Reel if prompted, then pick the file types you want it to open."
        Pop $0
        ${NSD_CreateLabel} 0 52u 295u 30u "Your current players stay selected until you confirm a change in Windows."
        Pop $0
    ${Else}
        SendMessage $0 ${WM_SETTEXT} 0 "STR:Finish"
        ${NSD_CreateCheckbox} 0 5u 295u 14u "&Open Reel now"
        Pop $LaunchBox
        ${NSD_Check} $LaunchBox
        ${NSD_CreateLabel} 0 32u 295u 30u "To change your default player later, open Windows Settings, go to Apps > Default apps and search for Reel."
        Pop $0
    ${EndIf}
    nsDialogs::Show
FunctionEnd

Function CompleteLeave
    ${If} $Defaults == 1
        ClearErrors
        ExecShell "open" "$SettingsUri"
        ${If} ${Errors}
            ClearErrors
            ExecShell "open" "ms-settings:defaultapps"
            ${If} ${Errors}
                MessageBox MB_OK "Open Windows Settings > Apps > Default apps and search for Reel."
            ${EndIf}
        ${EndIf}
    ${Else}
        ${NSD_GetState} $LaunchBox $0
        ${If} $0 == 1
            ExecShell "open" "$INSTDIR\Reel.exe"
        ${EndIf}
    ${EndIf}
FunctionEnd

!macro FileType ext
    !define ID "Reel.Media.${ext}"
    WriteRegStr HKCU "${CAPS}\FileAssociations" ".${ext}" "${ID}"
    WriteRegStr HKCU "${CLASSES}\${ID}" "" "Reel media file (.${ext})"
    WriteRegStr HKCU "${CLASSES}\${ID}" "FriendlyTypeName" "Reel media file (.${ext})"
    WriteRegStr HKCU "${CLASSES}\${ID}\DefaultIcon" "" '"$INSTDIR\Reel.exe",0'
    WriteRegStr HKCU "${CLASSES}\${ID}\shell\open\command" "" '${COMMAND}'
    WriteRegStr HKCU "${CLASSES}\.${ext}\OpenWithProgids" "${ID}" ""
    ${If} $RegisterExe == 1
        WriteRegStr HKCU "${EXEKEY}\SupportedTypes" ".${ext}" ""
    ${EndIf}
    !undef ID
!macroend

Section "Reel"
    !insertmacro CheckRunning
    SetOutPath "$INSTDIR"
    File /r "${WORK}\files\*"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    ClearErrors
    WriteRegStr HKCU "${ARP}" "DisplayName" "Reel"
    WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${ARP}" "Publisher" "BOBWORKS-XR"
    WriteRegStr HKCU "${ARP}" "DisplayIcon" '"$INSTDIR\Reel.exe",0'
    WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${ARP}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegStr HKCU "${ARP}" "URLInfoAbout" "https://github.com/BOBWORKS-XR/reel-media-player"
    WriteRegDWORD HKCU "${ARP}" "EstimatedSize" ${KB}
    WriteRegDWORD HKCU "${ARP}" "NoModify" 1
    WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
    ${If} $RegisterExe == 1
        WriteRegStr HKCU "${EXEKEY}" "FriendlyAppName" "Reel"
        WriteRegStr HKCU "${EXEKEY}\shell\open\command" "" '${COMMAND}'
        WriteRegStr HKCU "${EXEKEY}\DefaultIcon" "" '"$INSTDIR\Reel.exe",0'
    ${EndIf}
    WriteRegStr HKCU "${CAPS}" "ApplicationName" "Reel"
    WriteRegStr HKCU "${CAPS}" "ApplicationDescription" "Play audio, video, DVDs and Blu-rays with Reel."
    WriteRegStr HKCU "${CAPS}" "ApplicationIcon" '"$INSTDIR\Reel.exe",0'
    !include "${WORK}\Types.nsh"
    WriteRegStr HKCU "${LINKS}" "Reel" "${CAPS}"
    ${If} ${Errors}
        !insertmacro StopSetup "Windows could not register Reel. Run setup again to repair the installation."
    ${EndIf}
    ${IfNot} ${FileExists} "$SMPROGRAMS\Reel Media Player.lnk"
        CreateShortcut "$SMPROGRAMS\Reel Media Player.lnk" "$INSTDIR\Reel.exe" "" "$INSTDIR\Reel.exe" 0
    ${EndIf}
    ReadRegDWORD $0 HKCU "${ARP}" "DesktopShortcut"
    ${If} $WantDesktop == 1
        ${IfNot} ${FileExists} "$DESKTOP\Reel Media Player.lnk"
            CreateShortcut "$DESKTOP\Reel Media Player.lnk" "$INSTDIR\Reel.exe" "" "$INSTDIR\Reel.exe" 0
        ${EndIf}
    ${ElseIf} $0 == 1
        !insertmacro RemoveOurShortcut "$DESKTOP\Reel Media Player.lnk"
    ${EndIf}
    WriteRegDWORD HKCU "${ARP}" "DesktopShortcut" $WantDesktop
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

Function un.onInit
    !insertmacro Initialize
    ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
    ${If} $INSTDIR != "${INSTALLROOT}"
    ${OrIf} $0 != "$INSTDIR"
        !insertmacro StopSetup "Run the installed copy of Reel's uninstaller."
    ${EndIf}
    !insertmacro CheckRunning
FunctionEnd

!macroundef FileType
!macro FileType ext
    DeleteRegValue HKCU "${CLASSES}\.${ext}\OpenWithProgids" "Reel.Media.${ext}"
    DeleteRegKey /ifempty HKCU "${CLASSES}\.${ext}\OpenWithProgids"
    DeleteRegKey /ifempty HKCU "${CLASSES}\.${ext}"
    DeleteRegKey HKCU "${CLASSES}\Reel.Media.${ext}"
!macroend

Section "Uninstall"
    !insertmacro CheckRunning
    ReadRegStr $0 HKCU "${LINKS}" "Reel"
    ${If} $0 == "${CAPS}"
        DeleteRegValue HKCU "${LINKS}" "Reel"
    ${EndIf}
    !include "${WORK}\Types.nsh"
    ReadRegStr $0 HKCU "${EXEKEY}\shell\open\command" ""
    ${If} $0 == '${COMMAND}'
        DeleteRegKey HKCU "${EXEKEY}"
    ${EndIf}
    DeleteRegKey HKCU "${CAPS}"
    DeleteRegKey /ifempty HKCU "Software\BOBWORKS-XR\Reel"
    DeleteRegKey /ifempty HKCU "Software\BOBWORKS-XR"
    ReadRegDWORD $0 HKCU "${ARP}" "DesktopShortcut"
    ${If} $0 == 1
        !insertmacro RemoveOurShortcut "$DESKTOP\Reel Media Player.lnk"
    ${EndIf}
    !insertmacro RemoveOurShortcut "$SMPROGRAMS\Reel Media Player.lnk"
    DeleteRegKey HKCU "${ARP}"
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
    !include "${WORK}\Remove.nsh"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
SectionEnd
