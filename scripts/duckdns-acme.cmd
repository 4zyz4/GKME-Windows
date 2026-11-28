@echo off
rem win-acme calls this wrapper as: create|delete <identifier> <record> <token>
rem The wrapper exists so the hook runs even when the PowerShell execution
rem policy is restricted or win-acme is invoked from an environment that does
rem not run .ps1 files directly.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0duckdns-acme.ps1" %*
exit /b %ERRORLEVEL%
