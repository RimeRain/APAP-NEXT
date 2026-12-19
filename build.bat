@echo off
rem APAP NEXT one-click build: front end and back end, then publish and verify.
rem The logic and Chinese prompts live in tools\launch.ps1, because non-ASCII text
rem inside a .bat file is not read reliably by cmd.
where pwsh >nul 2>&1
if errorlevel 1 (
    echo pwsh not found. Install PowerShell 7.4 or later, then open a new window.
    pause
    exit /b 1
)
pwsh -NoProfile -File "%~dp0tools\launch.ps1" -BuildOnly
exit /b %errorlevel%
