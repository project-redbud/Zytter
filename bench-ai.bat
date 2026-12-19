@echo off
chcp 65001 >nul
setlocal
rem Zytter AI balance benchmark runner (ASCII + CRLF; default: 10 accounts / 1000 matches)
rem Usage examples:
rem   bench-ai.bat                         run 10 accounts, 1000 matches on bench-data\zytter-bench.db
rem   bench-ai.bat --fresh                 rebuild a clean bench database first
rem   bench-ai.bat --accounts 4 --matches 20
rem   bench-ai.bat --db src\Zytter.Server\zytter.db   write into another SQLite file (server must be stopped)
pushd "%~dp0"
dotnet run --project tools\Zytter.Bench -c Release -- %*
set "EXITCODE=%ERRORLEVEL%"
popd
exit /b %EXITCODE%
