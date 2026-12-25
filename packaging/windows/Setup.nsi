; OpenRA2 open-source Zero-EA Windows x64 Setup.
; Runtime payload is staged by Build-WindowsRelease.ps1.
Unicode True
ManifestDPIAware True
RequestExecutionLevel user
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"
!include "nsDialogs.nsh"

Var OriginalGameFolder
Var OriginalGameFolderEdit

Name "OpenRA2 ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\OpenRA2\${VERSION}"
VIProductVersion "${FILEVERSION}"
VIAddVersionKey "ProductName" "OpenRA2"
VIAddVersionKey "FileDescription" "OpenRA2 Windows x64 Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "OpenRA Developers and Contributors"

!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenRA2-${VERSION}"
!define START "$SMPROGRAMS\OpenRA2 ${VERSION}"
!define MUI_ABORTWARNING
!define MUI_ICON "${ICON}"
!define MUI_WELCOMEPAGE_TEXT "Installs OpenRA2 (Red Alert 2 & Yuri's Revenge) with the Dual Launcher and Mod Manager for Windows x64. This installer contains zero EA game files. During setup, select your official Red Alert 2 and Yuri's Revenge installation folder to automatically extract and generate all original assets locally."
!define MUI_FINISHPAGE_RUN "$INSTDIR\RA2Launcher.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch OpenRA2"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${RUNTIME}\COPYING"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
Page custom OriginalGameFilesPage ImportOriginalGameFiles
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function OriginalGameFilesPage
	${If} ${FileExists} "$LOCALAPPDATA\OpenRA2\Content\ReleaseArt\current\uibits\ra2-skirmish.png"
		Abort
	${EndIf}
	!insertmacro MUI_HEADER_TEXT "Original game files" "Extract and generate all EA assets from your official game folder"
	nsDialogs::Create 1018
	Pop $0
	${If} $0 == error
		Abort
	${EndIf}

	${NSD_CreateLabel} 0 0 100% 34u "Choose your official Red Alert 2 and English Yuri's Revenge folder (containing ra2.mix, ra2md.mix, language.mix, langmd.mix, expandmd01.mix, MULTI.MIX, multimd.mix, MAPS01.MIX, MAPS02.MIX, mapsmd03.mix, MOVIES01.MIX, and Taunts)."
	Pop $0
	${NSD_CreateDirRequest} 0 40u 75% 13u "$OriginalGameFolder"
	Pop $OriginalGameFolderEdit
	SendMessage $OriginalGameFolderEdit ${EM_SETREADONLY} 1 0
	${NSD_CreateBrowseButton} 78% 39u 22% 15u "&Browse..."
	Pop $0
	${NSD_OnClick} $0 BrowseOriginalGameFolder
	${NSD_CreateButton} 78% 60u 22% 15u "&Clear"
	Pop $0
	${NSD_OnClick} $0 ClearOriginalGameFolder
	${NSD_CreateLabel} 0 60u 75% 42u "Click Next to import and generate all original game assets locally (takes about 45 seconds). Leave blank to skip and run OpenRA.AssetGenerator.exe --import-game later."
	Pop $0
	nsDialogs::Show
FunctionEnd

Function BrowseOriginalGameFolder
	Pop $0
	nsDialogs::SelectFolderDialog "Choose your official Red Alert 2 and Yuri's Revenge folder" "$OriginalGameFolder"
	Pop $0
	${If} $0 != error
		StrCpy $OriginalGameFolder $0
		${NSD_SetText} $OriginalGameFolderEdit "$OriginalGameFolder"
	${EndIf}
FunctionEnd

Function ClearOriginalGameFolder
	Pop $0
	StrCpy $OriginalGameFolder ""
	${NSD_SetText} $OriginalGameFolderEdit ""
FunctionEnd

Function ImportOriginalGameFiles
	${If} $OriginalGameFolder == ""
		Return
	${EndIf}
	${IfNot} ${FileExists} "$OriginalGameFolder\ra2.mix"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\ra2md.mix"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\language.mix"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\langmd.mix"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\expandmd01.mix"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\MULTI.MIX"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\multimd.mix"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\MAPS01.MIX"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\MAPS02.MIX"
	${OrIfNot} ${FileExists} "$OriginalGameFolder\mapsmd03.mix"
		MessageBox MB_ICONEXCLAMATION "Choose a complete official Red Alert 2 and Yuri's Revenge folder (missing required .mix archives), or clear the selection to skip."
		Abort
	${EndIf}

	ClearErrors
	ExecWait '"$INSTDIR\OpenRA.AssetGenerator.exe" --import-game "$OriginalGameFolder\."' $0
	${If} ${Errors}
	${OrIf} $0 != 0
		MessageBox MB_ICONEXCLAMATION "The original files could not be imported or generated. Check that the folder is a complete English Red Alert 2 and Yuri's Revenge installation (including MOVIES01.MIX and Taunts), or clear the selection to skip."
		Abort
	${EndIf}
FunctionEnd

Function .onInit
	${IfNot} ${RunningX64}
		MessageBox MB_ICONSTOP "OpenRA2 requires a Windows x64 environment."
		Abort
	${EndIf}
FunctionEnd

Function .onVerifyInstDir
	IfFileExists "$INSTDIR\*.*" 0 allowed
	Abort
	allowed:
FunctionEnd

Section "OpenRA2 runtime (required)" Core
	SectionIn RO
	IfFileExists "$INSTDIR\*.*" 0 +3
	SetErrorLevel 2
	Abort "Select an empty install folder."
	SetOutPath "$INSTDIR"
	File /r "${RUNTIME}\*"
	WriteUninstaller "$INSTDIR\Uninstall.exe"
	CreateDirectory "${START}"
	CreateShortcut "${START}\Play OpenRA2.lnk" "$INSTDIR\RA2Launcher.exe"
	CreateShortcut "${START}\Content import instructions.lnk" "$INSTDIR\CONTENT_IMPORT.txt"
	CreateShortcut "${START}\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
	WriteRegStr HKCU "${ARP}" "DisplayName" "OpenRA2 ${VERSION}"
	WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
	WriteRegStr HKCU "${ARP}" "Publisher" "OpenRA2"
	WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
	WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\RA2Launcher.exe"
	WriteRegStr HKCU "${ARP}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
	WriteRegDWORD HKCU "${ARP}" "NoModify" 1
	WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" Desktop
	CreateShortcut "$DESKTOP\OpenRA2 ${VERSION}.lnk" "$INSTDIR\RA2Launcher.exe"
SectionEnd

Section "Uninstall"
	!include "${UNINSTALL_FILES}"
	Delete "$INSTDIR\Uninstall.exe"
	RMDir "$INSTDIR"
	Delete "${START}\Play OpenRA2.lnk"
	Delete "${START}\Content import instructions.lnk"
	Delete "${START}\Uninstall.lnk"
	RMDir "${START}"
	Delete "$DESKTOP\OpenRA2 ${VERSION}.lnk"
	DeleteRegKey HKCU "${ARP}"
SectionEnd
