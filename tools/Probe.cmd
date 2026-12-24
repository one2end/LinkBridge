@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -Command "& { try { $ErrorActionPreference='Stop'; Add-Type -TypeDefinition (Get-Content -Raw -LiteralPath '.\Probe.cs'); [Probe]::Run() } catch { Write-Output $_.Exception.GetBaseException().Message } }" > LinkBridge.txt 2>&1
type LinkBridge.txt
pause
