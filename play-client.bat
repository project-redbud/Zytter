@echo off
rem Launch one Zytter client window.
rem   play-client.bat            -> normal client with BGM
rem   play-client.bat nobgm      -> client without BGM (use for the second player)
rem The two clients MUST log in with two DIFFERENT accounts.

rem Local development launcher: connects to the local server on http://127.0.0.1:17717.
rem The game itself defaults to the official server https://zytterserver.redbud.fun;
rem use the "第三方服务器" button in the login screen for any other server.

set GODOT=..\Godot\Godot_v4.8-stable_mono_win64.exe
if exist "Godot_v4.8-stable_mono_win64.exe" set GODOT=Godot_v4.8-stable_mono_win64.exe
set PROJECT=src\Zytter.Client

if not exist "%GODOT%" (
    echo Godot not found at %GODOT% - edit this file to fix the path.
    pause
    exit /b 1
)

if /i "%~1"=="nobgm" (
    start "" "%GODOT%" --path "%PROJECT%" -- --nobgm --server=http://127.0.0.1:17717
) else (
    start "" "%GODOT%" --path "%PROJECT%" -- --server=http://127.0.0.1:17717
)
