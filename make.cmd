@echo off
rem make release: builds the zip to attach to a GitHub release (Tools\make-release.ps1).
if /i "%~1"=="release" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tools\make-release.ps1"
    exit /b
)
echo Usage: make release
exit /b 1
