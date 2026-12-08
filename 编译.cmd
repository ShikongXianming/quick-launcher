@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
  pause & exit /b 1
)
echo Compiling 快捷启动器.exe ...
"%CSC%" /nologo /utf8output /target:winexe /codepage:65001 /optimize+ /platform:anycpu ^
 /win32icon:app.ico /win32manifest:app.manifest /out:快捷启动器.exe ^
 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll ^
 Core.cs Theme.cs Anim.cs Controls.cs GridView.cs FloatingWindow.cs MainForm.cs Library.cs EditDialog.cs SettingsPopup.cs Glass.cs AutoWatch.cs
if errorlevel 1 (
  echo.
  echo [FAILED] 编译失败，请查看上面的错误信息。
  pause & exit /b 1
)
echo.
echo [OK] 已生成 快捷启动器.exe
pause
