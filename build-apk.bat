@echo off
chcp 65001 >nul
setlocal
rem Zytter Android APK build script (Godot 4.8 mono, ASCII + CRLF; valid in both ANSI and UTF-8)
rem Prerequisites: Android SDK / JDK configured, Godot export templates installed.
rem IMPORTANT: must export in windowed mode - do NOT add --headless (the .NET project crashes there).
rem Output: src\Zytter.Client\build\zytter-debug.apk (debug-signed, installable on a real device)
rem Append "nopause" to skip the pause at the end (for terminals / automation).

set NOPAUSE=0
if /i "%~1"=="nopause" set NOPAUSE=1

pushd "%~dp0"

set GODOT=
if exist "Godot_v4.8-stable_mono_win64_console.exe" (
    set GODOT=Godot_v4.8-stable_mono_win64_console.exe
) else if exist "..\Godot\Godot_v4.8-stable_mono_win64_console.exe" (
    set GODOT=..\Godot\Godot_v4.8-stable_mono_win64_console.exe
) else if exist "%GODOT_EXE%" (
    set GODOT=%GODOT_EXE%
)
if "%GODOT%"=="" (
    echo Godot 4.8 mono console executable not found.
    echo Put Godot_v4.8-stable_mono_win64_console.exe in this folder or ..\Godot\,
    echo or set the GODOT_EXE environment variable to its full path.
    if "%NOPAUSE%"=="0" pause
    popd
    exit /b 1
)

set APK=%~dp0src\Zytter.Client\build\zytter-debug.apk
if not exist "src\Zytter.Client\build" mkdir "src\Zytter.Client\build"

echo ============================================
echo  Zytter Android APK build
echo ============================================
echo Godot : %GODOT%
echo Output: %APK%
echo.
"%GODOT%" --path "src\Zytter.Client" --export-debug "Android" "%APK%"
if errorlevel 1 goto fail

for %%F in ("%APK%") do echo Build finished: %%~fF ^(%%~zF bytes, %%~tF^)
echo Install: adb install -r "%APK%"
if "%NOPAUSE%"=="0" pause
popd
exit /b 0

:fail
echo.
echo Build FAILED - see the export log above.
if "%NOPAUSE%"=="0" pause
popd
exit /b 1
