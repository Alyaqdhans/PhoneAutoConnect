@echo off
rem Builds PhoneAutoConnect.exe with the C# compiler included in Windows (no SDK needed).
cd /d "%~dp0"
if not exist PhoneAutoConnect.ico powershell -NoProfile -ExecutionPolicy Bypass -File make-icons.ps1
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "WM=%WINDIR%\System32\WinMetadata"
"%FW%\csc.exe" /nologo /target:winexe /out:PhoneAutoConnect.exe ^
  /win32icon:PhoneAutoConnect.ico /win32manifest:app.manifest ^
  /resource:PhoneAutoConnect.ico /resource:PhoneAutoConnect-off.ico ^
  /r:"%WM%\Windows.Devices.winmd" /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Media.winmd" ^
  /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  PhoneAutoConnect.cs
if errorlevel 1 (
  echo Build failed. If PhoneAutoConnect is running, exit it from its tray menu first.
  exit /b 1
)
echo Built PhoneAutoConnect.exe
