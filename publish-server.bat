@echo off
chcp 65001 >nul
setlocal
rem Zytter server publish script (ASCII + CRLF; valid in both ANSI and UTF-8)
rem   publish-server.bat               framework-dependent Release build -> publish\server (needs .NET 10 runtime)
rem   publish-server.bat win-x64       self-contained Windows build     -> publish\server-win-x64
rem   publish-server.bat linux-x64     self-contained Linux build       -> publish\server-linux-x64
rem Append "nopause" to skip the pause at the end (for terminals / automation).

set RID=
set NOPAUSE=0
if /i "%~1"=="nopause" (
    set NOPAUSE=1
) else (
    set RID=%~1
    if /i "%~2"=="nopause" set NOPAUSE=1
)

pushd "%~dp0"

set OUT=publish\server
if not "%RID%"=="" set OUT=publish\server-%RID%

echo ============================================
echo  Zytter server publish
echo ============================================
if "%RID%"=="" (
    echo Mode  : framework-dependent Release ^(requires .NET 10 runtime on target^)
    echo Output: %OUT%
    dotnet publish src\Zytter.Server\Zytter.Server.csproj -c Release -o "%OUT%" --nologo
) else (
    echo Mode  : self-contained Release ^(bundled runtime^), RID=%RID%
    echo Output: %OUT%
    dotnet publish src\Zytter.Server\Zytter.Server.csproj -c Release -r "%RID%" --self-contained true -o "%OUT%" --nologo
)
if errorlevel 1 goto fail

echo.
echo Publish finished: %CD%\%OUT%
echo Run: enter that folder and start Zytter.Server.exe ^(Linux: ./Zytter.Server^)
echo Note: the SQLite file zytter.db lives in the working directory at startup;
echo       copy zytter.db manually when migrating existing data.
if "%NOPAUSE%"=="0" pause
popd
exit /b 0

:fail
echo.
echo Publish FAILED - see the errors above.
if "%NOPAUSE%"=="0" pause
popd
exit /b 1
