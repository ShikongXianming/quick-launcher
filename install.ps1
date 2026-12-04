# 快捷启动器 安装 / 修复脚本
# 用法（本机 PowerShell 执行策略是 Restricted，所以用 cmd 包一层，或按下面这样调用）：
#   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1
# 参数：
#   -Dir   安装目录（默认 C:\快捷方式，也就是被整合的那个文件夹）
#   -NoDesktop  不创建桌面快捷方式

param(
    [string]$Dir = 'C:\快捷方式',
    [switch]$NoDesktop
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcExe = Join-Path $here '快捷启动器.exe'

if (-not (Test-Path -LiteralPath $srcExe)) { throw "找不到源程序：$srcExe" }
if (-not (Test-Path -LiteralPath $Dir)) { New-Item -ItemType Directory -Force -Path $Dir | Out-Null }

$dstExe = Join-Path $Dir '快捷启动器.exe'
Copy-Item -LiteralPath $srcExe -Destination $dstExe -Force
"已复制程序 -> $dstExe"

$sh = New-Object -ComObject WScript.Shell

function New-Lnk([string]$path, [string]$desc) {
    $lnk = $sh.CreateShortcut($path)
    $lnk.TargetPath = $dstExe
    $lnk.WorkingDirectory = $Dir
    $lnk.IconLocation = "$dstExe,0"
    $lnk.Description = $desc
    $lnk.Save()
    "已创建快捷方式 -> $path"
}

if (-not $NoDesktop) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    New-Lnk (Join-Path $desktop '快捷启动器.lnk') "快捷启动器（$Dir 一键启动面板）"
}

$startMenu = [Environment]::GetFolderPath('Programs')
New-Lnk (Join-Path $startMenu '快捷启动器.lnk') "快捷启动器（$Dir 一键启动面板）"

""
"安装完成。"
"  程序位置：$dstExe"
"  呼出热键：Ctrl+Alt+Space（可在 快捷启动器.ini 里改）"
"  把新的快捷方式丢进 $Dir 后，按 F5 即可刷新到列表里。"
