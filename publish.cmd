@echo off
rem Builds the app into dist\TranslatePopup.exe (needs the .NET 10 Desktop Runtime, already on this PC).
setlocal
cd /d "%~dp0"
taskkill /IM TranslatePopup.exe /F >nul 2>&1
dotnet publish src\TranslatePopup\TranslatePopup.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist
if errorlevel 1 exit /b 1
echo.
echo Done: %~dp0dist\TranslatePopup.exe
