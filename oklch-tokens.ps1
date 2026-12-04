# OKLCH -> sRGB 精确换算 + WCAG 对比度校验
# 用途：把 Plan 里的 OKLCH token 换算成 sRGB hex（Plan 要求以 sRGB 为主），
#       并验证正文 4.5:1 / 辅助 3:1 是否达标。
$ErrorActionPreference = 'Stop'

function Oklch2Hex([double]$L, [double]$C, [double]$H) {
    $hr = $H * [Math]::PI / 180.0
    $a = $C * [Math]::Cos($hr)
    $b = $C * [Math]::Sin($hr)

    $l_ = $L + 0.3963377774 * $a + 0.2158037573 * $b
    $m_ = $L - 0.1055613458 * $a - 0.0638541728 * $b
    $s_ = $L - 0.0894841775 * $a - 1.2914855480 * $b
    $l = $l_ * $l_ * $l_
    $m = $m_ * $m_ * $m_
    $s = $s_ * $s_ * $s_

    $rl = 4.0767416621 * $l - 3.3077115913 * $m + 0.2309699292 * $s
    $gl = -1.2684380046 * $l + 2.6097574011 * $m - 0.3413193965 * $s
    $bl = -0.0041960863 * $l - 0.7034186147 * $m + 1.7076147010 * $s

    $out = @()
    foreach ($x in @($rl, $gl, $bl)) {
        # 线性 -> sRGB gamma
        if ($x -le 0.0031308) { $v = 12.92 * $x } else { $v = 1.055 * [Math]::Pow($x, 1.0 / 2.4) - 0.055 }
        if ($v -lt 0) { $v = 0 }
        if ($v -gt 1) { $v = 1 }
        $out += [int][Math]::Round($v * 255)
    }
    return ('#{0:X2}{1:X2}{2:X2}' -f $out[0], $out[1], $out[2])
}

function Srgb2Lum([string]$hex) {
    $r = [Convert]::ToInt32($hex.Substring(1, 2), 16) / 255.0
    $g = [Convert]::ToInt32($hex.Substring(3, 2), 16) / 255.0
    $b = [Convert]::ToInt32($hex.Substring(5, 2), 16) / 255.0
    $f = { param($c) if ($c -le 0.04045) { $c / 12.92 } else { [Math]::Pow(($c + 0.055) / 1.055, 2.4) } }
    return 0.2126 * (& $f $r) + 0.7152 * (& $f $g) + 0.0722 * (& $f $b)
}

function Contrast([string]$f, [string]$b) {
    $l1 = Srgb2Lum $f; $l2 = Srgb2Lum $b
    if ($l2 -gt $l1) { $t = $l1; $l1 = $l2; $l2 = $t }
    return [Math]::Round(($l1 + 0.05) / ($l2 + 0.05), 2)
}

# ---- 浅色中性色阶 ----
$neutral = [ordered]@{
    'neutral-950' = @(0.13, 0.005, 255)
    'neutral-900' = @(0.18, 0.006, 255)
    'neutral-700' = @(0.38, 0.008, 255)
    'neutral-500' = @(0.56, 0.008, 255)
    'neutral-400' = @(0.68, 0.007, 255)
    'neutral-300' = @(0.78, 0.006, 255)
    'neutral-200' = @(0.88, 0.005, 255)
    'neutral-100' = @(0.94, 0.004, 255)
    'neutral-050' = @(0.97, 0.003, 255)
    'neutral-020' = @(0.99, 0.002, 255)
    'neutral-000' = @(1.00, 0.000, 255)
}
# ---- 强调色 ----
$accent = [ordered]@{
    'accent-600' = @(0.52, 0.21, 255)
    'accent-500' = @(0.60, 0.22, 255)
    'accent-400' = @(0.68, 0.20, 255)
    'accent-200' = @(0.84, 0.12, 255)
    'accent-100' = @(0.93, 0.07, 255)
}
# ---- 语义色 ----
$semantic = [ordered]@{
    'danger-500'  = @(0.55, 0.22, 28)
    'warning-500' = @(0.70, 0.18, 70)
    'success-500' = @(0.62, 0.18, 155)
    'info-500'    = @(0.65, 0.12, 220)
}
# ---- 深色模式（独立 Token 集，非反转）----
$dark = [ordered]@{
    'dark-base'    = @(0.14, 0.005, 255)
    'dark-raised'  = @(0.185, 0.006, 255)
    'dark-overlay' = @(0.225, 0.006, 255)
    'dark-border'  = @(0.300, 0.008, 255)
    'dark-muted'   = @(0.620, 0.008, 255)
    'dark-subtle'  = @(0.720, 0.008, 255)
    'dark-text'    = @(0.920, 0.004, 255)
}

$hex = @{}
"=== 浅色中性 ==="
foreach ($k in $neutral.Keys) {
    $v = $neutral[$k]
    $h = Oklch2Hex $v[0] $v[1] $v[2]
    $hex[$k] = $h
    "{0,-14} oklch({1:P0} {2} {3})  ->  {4}" -f $k, $v[0], $v[1], $v[2], $h
}
"`n=== 强调色 / 语义色 ==="
foreach ($k in $accent.Keys) { $v = $accent[$k]; $h = Oklch2Hex $v[0] $v[1] $v[2]; $hex[$k] = $h; "{0,-14} -> {1}" -f $k, $h }
foreach ($k in $semantic.Keys) { $v = $semantic[$k]; $h = Oklch2Hex $v[0] $v[1] $v[2]; $hex[$k] = $h; "{0,-14} -> {1}" -f $k, $h }
"`n=== 深色 Token ==="
foreach ($k in $dark.Keys) { $v = $dark[$k]; $h = Oklch2Hex $v[0] $v[1] $v[2]; $hex[$k] = $h; "{0,-14} -> {1}" -f $k, $h }

# 深色模式强调色：chroma -15%、lightness +8%
$dAcc = Oklch2Hex (0.60 * 1.08) (0.22 * 0.85) 255
$dAccHover = Oklch2Hex (0.68 * 1.08) (0.20 * 0.85) 255
$dAccSel = Oklch2Hex 0.42 0.10 255
$dAccTint = Oklch2Hex 0.28 0.06 255
"`n=== 深色强调色（chroma -15%, L +8%）==="
"dark-accent-500 -> $dAcc"
"dark-accent-400 -> $dAccHover"
"dark-accent-200 -> $dAccSel"
"dark-accent-100 -> $dAccTint"
$hex['dark-accent-500'] = $dAcc
$hex['dark-accent-400'] = $dAccHover
$hex['dark-accent-200'] = $dAccSel
$hex['dark-accent-100'] = $dAccTint

"`n=== WCAG 对比度 ==="
$checks = @(
    @('正文 neutral-700 / neutral-050', $hex['neutral-700'], $hex['neutral-050'], 4.5),
    @('正文 neutral-700 / neutral-020', $hex['neutral-700'], $hex['neutral-020'], 4.5),
    @('标题 neutral-900 / neutral-020', $hex['neutral-900'], $hex['neutral-020'], 4.5),
    @('辅助 neutral-500 / neutral-050', $hex['neutral-500'], $hex['neutral-050'], 3.0),
    @('辅助 neutral-500 / neutral-020', $hex['neutral-500'], $hex['neutral-020'], 3.0),
    @('强调字 accent-500 / neutral-020', $hex['accent-500'], $hex['neutral-020'], 4.5),
    @('强调字 accent-600 / neutral-020', $hex['accent-600'], $hex['neutral-020'], 4.5),
    @('白字 / accent-500', '#F2F7FF', $hex['accent-500'], 4.5),
    @('深色正文 dark-text / dark-base', $hex['dark-text'], $hex['dark-base'], 4.5),
    @('深色辅助 dark-muted / dark-base', $hex['dark-muted'], $hex['dark-base'], 3.0),
    @('深色强调 dark-accent-500 / dark-raised', $dAcc, $hex['dark-raised'], 4.5)
)
foreach ($c in $checks) {
    $ratio = Contrast $c[1] $c[2]
    $ok = if ($ratio -ge $c[3]) { 'PASS' } else { 'FAIL' }
    "{0,-34} {1,6}:1  (要求 {2}:1)  {3}" -f $c[0], $ratio, $c[3], $ok
}

"`n=== C# 常量（可直接粘贴）==="
foreach ($k in $hex.Keys) { '        public static readonly Color {0} = ColorTranslator.FromHtml("{1}");' -f ($k -replace '-', '_'), $hex[$k] }
