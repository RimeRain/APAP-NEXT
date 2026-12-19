@echo off
rem APAP NEXT quick start. The logic and Chinese prompts live in tools\launch.ps1,
rem because non-ASCII text inside a .bat file is not read reliably by cmd.
rem   start.bat         launch the newest build (build first if there is none)
rem   start.bat -Build  rebuild, close the running workbench, then launch (same as dev.bat)
where pwsh >nul 2>&1
if errorlevel 1 (
    echo pwsh not found. Install PowerShell 7.4 or later, then open a new window.
    pause
    exit /b 1
)
pwsh -NoProfile -File "%~dp0tools\launch.ps1" %*
exit /b %errorlevel%
