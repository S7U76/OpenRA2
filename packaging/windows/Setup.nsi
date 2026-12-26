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

!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenRA2"
!define START "$SMPROGRAMS\OpenRA2"

Name "OpenRA2 ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\OpenRA2"
InstallDirRegKey HKCU "${ARP}" "InstallLocation"
VIProductVersion "${FILEVERSION}"
VIAddVersionKey "ProductName" "OpenRA2"
VIAddVersionKey "FileDescription" "OpenRA2 Windows x64 Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 Sami Saad (S7U76) and OpenRA Contributors"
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

Function IsAllowedInstallDir
	Push $R0
	Push $R1

	; Allow empty or non-existent directories.
	IfFileExists "$INSTDIR\*.*" 0 allowed
	; Allow in-place upgrades over an existing OpenRA2 installation.
	IfFileExists "$INSTDIR\RA2Launcher.exe" allowed 0
	IfFileExists "$INSTDIR\OpenRA2.exe" allowed 0

	; Also allow the parent folder if it only contains legacy versioned OpenRA2 folders (e.g. 1.0.24).
	FindFirst $R0 $R1 "$INSTDIR\*.*"
	${If} $R0 == ""
		Goto allowed
	${EndIf}

	check_entry:
		${If} $R1 == ""
			FindClose $R0
			Goto allowed
		${EndIf}
		${If} $R1 != "."
		${AndIf} $R1 != ".."
			IfFileExists "$INSTDIR\$R1\RA2Launcher.exe" next_entry 0
			IfFileExists "$INSTDIR\$R1\OpenRA2.exe" next_entry 0
			FindClose $R0
			StrCpy $0 "0"
			Goto done
		${EndIf}
	next_entry:
		FindNext $R0 $R1
		Goto check_entry

	allowed:
	StrCpy $0 "1"

	done:
	Pop $R1
	Pop $R0
FunctionEnd

Function .onVerifyInstDir
	Call IsAllowedInstallDir
	${If} $0 != "1"
		Abort
	${EndIf}
FunctionEnd

; Waits for RA2Launcher.exe / OpenRA2.exe in directory $R9 to exit before upgrading/uninstalling.
Function WaitForRunningAppInDir
	Push $0
	Push $1
	Push $2

	${IfNot} ${FileExists} "$R9\RA2Launcher.exe"
	${AndIfNot} ${FileExists} "$R9\OpenRA2.exe"
		Goto wait_done
	${EndIf}

	retry_check:
	StrCpy $1 0
	wait_loop:
		StrCpy $2 "0"
		${If} ${FileExists} "$R9\RA2Launcher.exe"
			ClearErrors
			FileOpen $0 "$R9\RA2Launcher.exe" a
			${If} ${Errors}
				StrCpy $2 "1"
			${Else}
				FileClose $0
			${EndIf}
		${EndIf}
		${If} $2 == "0"
		${AndIf} ${FileExists} "$R9\OpenRA2.exe"
			ClearErrors
			FileOpen $0 "$R9\OpenRA2.exe" a
			${If} ${Errors}
				StrCpy $2 "1"
			${Else}
				FileClose $0
			${EndIf}
		${EndIf}

		${If} $2 == "0"
			Goto wait_done
		${EndIf}

		IntOp $1 $1 + 1
		${If} $1 < 12
			Sleep 250
			Goto wait_loop
		${EndIf}

	MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "OpenRA2 or RA2Launcher is currently running in:$\r$\n$R9$\r$\n$\r$\nPlease close it and click Retry to continue updating." IDRETRY retry_check
	Pop $2
	Pop $1
	Pop $0
	Abort "Update canceled because OpenRA2 is still running."

	wait_done:
	Pop $2
	Pop $1
	Pop $0
FunctionEnd

; Automatically migrates and removes legacy versioned installs (OpenRA2-1.0.24, etc.)
; while keeping all user assets, settings, saves, and maps in %LOCALAPPDATA%\OpenRA2 untouched.
Function CleanupLegacyVersionedInstalls
	Push $R0
	Push $R1
	Push $R2
	Push $R3
	Push $R9

	StrCpy $R0 0
	enum_loop:
		EnumRegKey $R1 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall" $R0
		${If} $R1 == ""
			Goto enum_done
		${EndIf}

		StrCpy $R2 $R1 8
		${If} $R2 == "OpenRA2-"
			ReadRegStr $R9 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\$R1" "InstallLocation"
			${If} $R9 != ""
			${AndIf} $R9 != "$INSTDIR"
				Call WaitForRunningAppInDir
				${If} ${FileExists} "$R9\Uninstall.exe"
					DetailPrint "Migrating previous OpenRA2 installation ($R1)..."
					ExecWait '"$R9\Uninstall.exe" /S _?=$R9'
					Sleep 200
					Delete "$R9\Uninstall.exe"
					RMDir "$R9"
				${EndIf}
			${EndIf}

			DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\$R1"

			; Only advance the index if the key could not be removed (prevents skipping or infinite loops).
			EnumRegKey $R3 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall" $R0
			${If} $R3 == $R1
				IntOp $R0 $R0 + 1
			${EndIf}
		${Else}
			IntOp $R0 $R0 + 1
		${EndIf}
		Goto enum_loop

	enum_done:
	Pop $R9
	Pop $R3
	Pop $R2
	Pop $R1
	Pop $R0
FunctionEnd

Section "OpenRA2 runtime (required)" Core
	SectionIn RO
	Call IsAllowedInstallDir
	${If} $0 != "1"
		SetErrorLevel 2
		Abort "Select an empty folder or an existing OpenRA2 installation folder."
	${EndIf}

	; Migrate any legacy versioned OpenRA2-* installations (e.g. 1.0.24) first.
	Call CleanupLegacyVersionedInstalls

	; Wait for any running OpenRA2/RA2Launcher instance in the target folder.
	StrCpy $R9 "$INSTDIR"
	Call WaitForRunningAppInDir

	; Cleanly remove previous runtime files when upgrading in place (user data in %LOCALAPPDATA%\OpenRA2 is untouched).
	${If} ${FileExists} "$INSTDIR\Uninstall.exe"
		DetailPrint "Removing previous OpenRA2 runtime files..."
		ExecWait '"$INSTDIR\Uninstall.exe" /S _?=$INSTDIR'
		Sleep 200
		Delete "$INSTDIR\Uninstall.exe"
	${EndIf}

	SetOutPath "$INSTDIR"
	File /r "${RUNTIME}\*"
	WriteUninstaller "$INSTDIR\Uninstall.exe"
	CreateDirectory "${START}"
	CreateShortcut "${START}\Play OpenRA2.lnk" "$INSTDIR\RA2Launcher.exe"
	CreateShortcut "${START}\Content import instructions.lnk" "$INSTDIR\CONTENT_IMPORT.txt"
	CreateShortcut "${START}\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
	WriteRegStr HKCU "${ARP}" "DisplayName" "OpenRA2"
	WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
	WriteRegStr HKCU "${ARP}" "Publisher" "OpenRA2"
	WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
	WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\RA2Launcher.exe"
	WriteRegStr HKCU "${ARP}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
	WriteRegDWORD HKCU "${ARP}" "NoModify" 1
	WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" Desktop
	CreateShortcut "$DESKTOP\OpenRA2.lnk" "$INSTDIR\RA2Launcher.exe"
SectionEnd

Section "Uninstall"
	!include "${UNINSTALL_FILES}"
	Delete "$INSTDIR\Uninstall.exe"
	RMDir "$INSTDIR"
	Delete "${START}\Play OpenRA2.lnk"
	Delete "${START}\Content import instructions.lnk"
	Delete "${START}\Uninstall.lnk"
	RMDir "${START}"
	Delete "$DESKTOP\OpenRA2.lnk"
	DeleteRegKey HKCU "${ARP}"
SectionEnd
