@echo off
cd /d "%~dp0"
dotnet run --project CodeBreaker.Admin -c Release -- "%~dp0CodeBreaker.Server\levels.json"
if errorlevel 1 pause
