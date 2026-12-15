@echo off
cd /d "%~dp0"
set "EXE=src\Desktop\bin\Debug\net8.0-windows10.0.19041.0\Apap.Desktop.exe"
if not exist "%EXE%" (
    dotnet build "src\Desktop\Apap.Desktop.csproj" --nologo
)
start "" "%EXE%"
