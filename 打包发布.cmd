@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] 未找到 csc.exe，需要 .NET Framework 4.x 环境。
  pause
  exit /b 1
)

echo [1/3] 正在编译主程序 快捷启动器.exe ...
"%CSC%" /nologo /utf8output /warn:4 /target:winexe /codepage:65001 /optimize+ /platform:anycpu ^
 /win32icon:app.ico /win32manifest:app.manifest /out:快捷启动器.exe ^
 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll ^
 Core.cs Theme.cs Anim.cs Controls.cs GridView.cs FloatingWindow.cs MainForm.cs Library.cs EditDialog.cs SettingsPopup.cs Glass.cs AutoWatch.cs
if errorlevel 1 (
  echo [FAILED] 主程序编译失败。
  pause
  exit /b 1
)

if not exist "release" mkdir "release"

echo [2/3] 正在打包单文件安装程序 release\快捷启动器-安装程序.exe ...
"%CSC%" /nologo /utf8output /warn:4 /target:winexe /codepage:65001 /optimize+ /platform:anycpu ^
 /win32icon:app.ico /win32manifest:app.manifest ^
 /resource:快捷启动器.exe,QuickLaunch.AppExe ^
 /resource:使用说明.txt,QuickLaunch.ReadmeTxt ^
 /out:release\快捷启动器-安装程序.exe ^
 /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
 Setup.cs
if errorlevel 1 (
  echo [FAILED] 安装程序编译失败。
  pause
  exit /b 1
)

echo [3/3] 正在生成绿色便携版 release\快捷启动器-绿色便携版.zip ...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
 "Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem; $zipPath = Join-Path (Get-Location) 'release\快捷启动器-绿色便携版.zip'; if (Test-Path $zipPath) { Remove-Item -Force $zipPath }; $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create); try { [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path (Get-Location) '快捷启动器.exe'), '快捷启动器/快捷启动器.exe', [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null; [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path (Get-Location) '使用说明.txt'), '快捷启动器/使用说明.txt', [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null; $zip.CreateEntry('快捷启动器/快捷方式/') | Out-Null } finally { $zip.Dispose() }"
if errorlevel 1 (
  echo [FAILED] 绿色便携版打包失败。
  pause
  exit /b 1
)

echo.
echo [OK] 打包发布完成！输出目录：%~dp0release\
echo   - 快捷启动器-安装程序.exe    (单文件安装程序，可直接发给他人双击安装)
echo   - 快捷启动器-绿色便携版.zip  (纯净绿色免安装版，不含个人配置和快捷方式)
echo.
pause
