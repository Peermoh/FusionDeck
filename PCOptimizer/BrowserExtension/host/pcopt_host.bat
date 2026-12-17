@echo off
rem PC Optimizer browser extension host: starts the PowerShell relay next to this file.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0pcopt_host.ps1" %*
