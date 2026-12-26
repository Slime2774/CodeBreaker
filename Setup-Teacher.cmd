@echo off
setlocal
cd /d "%~dp0"
dotnet run --project CodeBreaker.Server -c Release --no-launch-profile -- --setup-teacher
pause
