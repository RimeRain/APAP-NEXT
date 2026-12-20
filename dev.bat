@echo off
rem APAP NEXT dev start: rebuild (front end and back end), then launch the new build.
rem The logic and Chinese prompts live in tools\launch.ps1, because non-ASCII text
rem inside a .bat file is not read reliably by cmd.
rem A running workbench is closed first; a failed build stops here and nothing is launched.
where pwsh >nul 2>&1
if errorlevel 1 (
    echo pwsh not found. Install PowerShell 7.4 or later, then open a new window.
    pause
    exit /b 1
)
pwsh -NoProfile -File "%~dp0tools\launch.ps1" -Build
exit /b %errorlevel%
