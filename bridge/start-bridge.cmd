@echo off
rem Windows Island DSH Bridge - double-click launcher (ASCII-only batch; UI text is UTF-8 from Node).
rem Requires Node.js 22.15+ (24 LTS recommended). Keep this window open; Ctrl+C stops the bridge.
chcp 65001 >nul
title Windows Island DSH Bridge
cd /d "%~dp0"

where node >nul 2>nul
if errorlevel 1 (
  echo [ERROR] node.exe not found. Install Node.js 22.15+ ^(24 LTS recommended^) and add it to PATH.
  pause
  exit /b 1
)

echo Starting Windows Island DSH Bridge...
echo Default endpoint: http://127.0.0.1:8787/status
echo The effective port / DSH home are printed below. Keep this window open.
echo Optional env: ISLAND_BRIDGE_PORT, ISLAND_BRIDGE_HOST, DSH_HOME, ISLAND_COST_METER_LIB
echo.
node "%~dp0bridge.mjs"
echo.
echo Bridge exited.
pause
