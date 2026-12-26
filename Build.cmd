@echo off
cd /d "%~dp0"
set CSC="%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set WV2=/r:Windows\lib\Microsoft.Web.WebView2.Core.dll /r:Windows\lib\Microsoft.Web.WebView2.WinForms.dll
set RES=/resource:Windows\web\index.html,LinkBridge.web.index.html
set REFS=/r:System.Web.Extensions.dll /r:System.Core.dll
set SRC=Windows\Bridge.cs Windows\Controls.cs Windows\Browser.cs Windows\Folders.cs Windows\Cable.cs Windows\ProductUI.cs Windows\ShortcutManager.cs Windows\UiTokens.cs Windows\ReverseInput.cs Windows\Session.cs Windows\Layout.cs Windows\Settings.cs Windows\Transfers.cs Windows\WebUI.cs Windows\OtiBridge.cs Windows\OtiLink.cs Windows\Deployment.cs
if not exist dist\windows-only mkdir dist\windows-only
%CSC% /nologo /codepage:65001 /target:winexe /win32icon:Windows\LinkBridge.ico %WV2% %RES% %REFS% /out:dist\windows-only\LinkBridge.exe %SRC%
if errorlevel 1 exit /b 1
copy /Y Windows\lib\*.dll dist\windows-only\ >nul
if not exist dist\windows-only\web mkdir dist\windows-only\web
copy /Y Windows\web\index.html dist\windows-only\web\ >nul
%CSC% /nologo /codepage:65001 %WV2% %RES% %REFS% /out:dist\windows-only\Test.exe /main:Test %SRC% tests\Test.cs
if errorlevel 1 exit /b 1
dist\windows-only\Test.exe
if errorlevel 1 exit /b 1
%CSC% /nologo /codepage:65001 %WV2% %RES% %REFS% /out:dist\windows-only\ReverseInputTest.exe /main:ReverseTestMain %SRC% tests\ReverseInputTest.cs
if errorlevel 1 exit /b 1
dist\windows-only\ReverseInputTest.exe
if errorlevel 1 exit /b 1
