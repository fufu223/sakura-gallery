#requires -Version 5.1
<#
.SYNOPSIS
在 Windows 桌面运行画集艺术室原型（--atelier）并截取多路由、双外观与 1280×800 / 1920×1080 实机截图。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repoRoot 'dist\V003-cel\映集.exe'
$dataset = 'F:\DSH\workspace\datasets'
if (-not [IO.File]::Exists($exe)) { throw "找不到发布程序 $exe，请先执行 build.ps1。" }
if (-not [IO.Directory]::Exists($dataset)) { throw "找不到数据集目录 $dataset。" }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
if (-not ('AtelierVerify.Native' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
namespace AtelierVerify {
    public static class Native {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    }
}
'@
}
[void][AtelierVerify.Native]::SetProcessDPIAware()

$runId = [guid]::NewGuid().ToString('N').Substring(0, 8)
$runRoot = Join-Path $PSScriptRoot "runs\atelier-$runId"
$profileRoot = Join-Path $runRoot 'profile'
$shotsRoot = Join-Path $runRoot 'shots'
$null = New-Item -ItemType Directory -Force -Path $profileRoot, $shotsRoot

$automation = [Windows.Automation.AutomationElement]
$descendants = [Windows.Automation.TreeScope]::Descendants

function Wait-For([System.Diagnostics.Process]$Proc, [scriptblock]$Probe, [string]$Desc, [int]$Seconds = 25) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
        if ($Proc.HasExited) { throw "应用提前退出，退出码 $($Proc.ExitCode)（$Desc）" }
        try {
            $res = & $Probe
            if ($res) { return $res }
        } catch [Windows.Automation.ElementNotAvailableException] {
        }
        Start-Sleep -Milliseconds 120
    }
    throw "等待超时（${Seconds}s）：$Desc"
}

function Find-Id($Win, [string]$Id) {
    $cond = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, $Id)
    $el = $Win.FindFirst($descendants, $cond)
    if ($el -and -not $el.Current.IsOffscreen) { return $el }
}

function Invoke-Id($Proc, $Win, [string]$Id) {
    $el = Wait-For $Proc {
        $b = Find-Id $Win $Id
        if ($b -and $b.Current.IsEnabled) { $b }
    } "可点击控件 $Id"
    $el.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Save-Shot([IntPtr]$Hwnd, [string]$Name) {
    $rect = [AtelierVerify.Native+Rect]::new()
    if (-not [AtelierVerify.Native]::GetWindowRect($Hwnd, [ref]$rect)) { throw "GetWindowRect 失败" }
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    if ($w -le 0 -or $h -le 0) { throw "窗口尺寸无效：${w}x${h}" }
    $bmp = [Drawing.Bitmap]::new($w, $h, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    try {
        $hdc = $g.GetHdc()
        try {
            if (-not [AtelierVerify.Native]::PrintWindow($Hwnd, $hdc, 2)) {
                [void][AtelierVerify.Native]::PrintWindow($Hwnd, $hdc, 0)
            }
        } finally {
            $g.ReleaseHdc($hdc)
        }
        $out = Join-Path $shotsRoot $Name
        $bmp.Save($out, [Drawing.Imaging.ImageFormat]::Png)
        return $out
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Start-Atelier([string[]]$AppArgs, [string]$DataDir) {
    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $exe
    $psi.WorkingDirectory = $repoRoot
    $psi.UseShellExecute = $false
    $psi.Environment['PRISMSHELF_DATA'] = $DataDir
    $psi.Environment['PRISMSHELF_SOFTWARE_RENDER'] = '1'
    $psi.Arguments = ($AppArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $proc = [Diagnostics.Process]::Start($psi)
    $byPid = [Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $proc.Id)
    $byId = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'AtelierWindow')
    $match = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($byPid, $byId))
    $win = Wait-For $proc {
        $el = $automation::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $match)
        if ($el -and $el.Current.NativeWindowHandle) { return $el }
    } 'AtelierWindow 启动'
    return @($proc, $win, [IntPtr]$win.Current.NativeWindowHandle)
}

function Stop-Atelier($Proc) {
    if ($Proc -and -not $Proc.HasExited) {
        $null = $Proc.CloseMainWindow()
        if (-not $Proc.WaitForExit(3000)) { $Proc.Kill() }
    }
}

$captured = [Collections.Generic.List[string]]::new()

# 1. 全量数据集 1280x800 多路由与双主题验收
$proc, $win, $hwnd = Start-Atelier @('--atelier', '--dir', $dataset, '--width', '1280', '--height', '800') $profileRoot
try {
    $null = Wait-For $proc { Find-Id $win 'AtelierHeroOpen' } '展厅 Hero'
    $null = Wait-For $proc { Find-Id $win 'WallModeBento' } '展墙工具栏'
    Start-Sleep -Milliseconds 2200
    $captured.Add((Save-Shot $hwnd '01-exhibition-home-1280.png'))

    $exhList = Wait-For $proc { Find-Id $win 'AtelierExhibitionList' } '展厅列表'
    $exhScroll = $exhList.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    $exhScroll.Scroll([Windows.Automation.ScrollAmount]::NoAmount, [Windows.Automation.ScrollAmount]::LargeIncrement)
    Start-Sleep -Milliseconds 1600
    $captured.Add((Save-Shot $hwnd '02-exhibition-wall-1280.png'))
    $tile = Wait-For $proc { Find-Id $win 'AtelierTile' } '作品墙可见画片'
    $tile.SetFocus()
    if ([Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $proc.Id) { throw '画片未获得焦点。' }
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $null = Wait-For $proc { Find-Id $win 'AtelierLightboxClose' } '从作品墙进入详情'
    Invoke-Id $proc $win 'AtelierLightboxClose'
    $null = Wait-For $proc { Find-Id $win 'AtelierTile' } '返回作品墙'

    $exhScroll.SetScrollPercent(-1, 0)
    Start-Sleep -Milliseconds 300
    Invoke-Id $proc $win 'ThemeCard_sky'
    Start-Sleep -Milliseconds 600
    Invoke-Id $proc $win 'WallModeCel'
    $exhScroll.Scroll([Windows.Automation.ScrollAmount]::NoAmount, [Windows.Automation.ScrollAmount]::LargeIncrement)
    Start-Sleep -Milliseconds 1600
    $captured.Add((Save-Shot $hwnd '03-exhibition-cel-mode-1280.png'))

    Invoke-Id $proc $win 'RouteCollections'
    $null = Wait-For $proc { Find-Id $win 'CollectionCard' } '典藏目录卡'
    Start-Sleep -Milliseconds 1800
    $captured.Add((Save-Shot $hwnd '04-collections-catalog-1280.png'))

    Invoke-Id $proc $win 'CollectionCard'
    $null = Wait-For $proc { Find-Id $win 'CollectionBackBtn' } '系列详情页'
    Start-Sleep -Milliseconds 1500
    $captured.Add((Save-Shot $hwnd '05-collection-detail-1280.png'))

    Invoke-Id $proc $win 'RouteFavorites'
    $null = Wait-For $proc { Find-Id $win 'ShelfFilter_本命精选' } '我的收藏展架'
    Start-Sleep -Milliseconds 1600
    $captured.Add((Save-Shot $hwnd '06-favorites-1280.png'))

    Invoke-Id $proc $win 'RouteExplore'
    $null = Wait-For $proc { Find-Id $win 'ArtistCard' } '画师索引'
    Start-Sleep -Milliseconds 1600
    $captured.Add((Save-Shot $hwnd '07-explore-1280.png'))

    Invoke-Id $proc $win 'RouteExhibition'
    $null = Wait-For $proc { Find-Id $win 'AtelierHeroOpen' } '回到展厅'
    Start-Sleep -Milliseconds 800
    Invoke-Id $proc $win 'AtelierHeroOpen'
    $null = Wait-For $proc { Find-Id $win 'AtelierLightboxReveal' } '详情默认显示信息卡'
    $null = Wait-For $proc { (Find-Id $win 'RailGalleryBtn') -and (Find-Id $win 'AtelierSearchBox') -and -not (Find-Id $win 'AtelierHeroOpen') } '侧栏和顶栏可用，来源页面已收起'
    $counter = Wait-For $proc { Find-Id $win 'AtelierLightboxCounter' } '当前图片序号'
    $page = [int](($counter.Current.Name -split '/')[0].Trim())
    $start = $page - 1 - (($page - 1) % 5)
    $target = if ((Find-Id $win "AtelierFilmstripItem_$($start + 1)") -and $page -eq $start + 1) { $start + 1 } else { $start }
    Invoke-Id $proc $win "AtelierFilmstripItem_$target"
    $null = Wait-For $proc { (Find-Id $win 'AtelierLightboxCounter').Current.Name -match "^$($target + 1) /" } '点选缩略图后页码更新'
    Invoke-Id $proc $win 'AtelierLightboxNext'
    Invoke-Id $proc $win 'AtelierLightboxPrev'
    $null = Wait-For $proc { (Find-Id $win "AtelierFilmstripItem_$target").Current.ItemStatus -eq '当前画作' } '主图翻页同步选中缩略图'
    $groupNext = Find-Id $win 'AtelierFilmstripNext'
    if ($groupNext.Current.IsEnabled) {
        Invoke-Id $proc $win 'AtelierFilmstripNext'
        $null = Wait-For $proc { Find-Id $win "AtelierFilmstripItem_$($start + 5)" } '浏览下一组缩略图'
        Invoke-Id $proc $win 'AtelierFilmstripPrev'
    }
    Start-Sleep -Milliseconds 900
    $captured.Add((Save-Shot $hwnd '08-lightbox-1280.png'))
    Invoke-Id $proc $win 'AtelierLightboxInfo'
    $null = Wait-For $proc { -not (Find-Id $win 'AtelierLightboxReveal') } '信息卡收起'
    Invoke-Id $proc $win 'AtelierLightboxClose'
    $null = Wait-For $proc { Find-Id $win 'AtelierHeroOpen' } '返回展厅原位置'

    Invoke-Id $proc $win 'RailAnimeBtn'
    $null = Wait-For $proc { Find-Id $win 'AtelierDrawerClose' } '番剧占位触发抽屉置顶打开'
    Start-Sleep -Milliseconds 300
    Invoke-Id $proc $win 'RailGalleryBtn'
    $null = Wait-For $proc { -not (Find-Id $win 'AtelierDrawerClose') } '切回画集关闭抽屉不残留'
    Start-Sleep -Milliseconds 300

    $searchEl = Wait-For $proc { Find-Id $win 'AtelierSearchBox' } '顶部搜索框'
    $valPat = $searchEl.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $valPat.SetValue('Wall')
    $null = Wait-For $proc { Find-Id $win 'AtelierSearchResults' } '搜索下拉结果'
    Start-Sleep -Milliseconds 1200
    $captured.Add((Save-Shot $hwnd '11-search-dropdown-1280.png'))
    $valPat.SetValue('orange_eyes')
    $results = Wait-For $proc { Find-Id $win 'AtelierSearchResults' } '可选搜索结果'
    $itemType = [Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
    $pieceBadge = [Windows.Automation.PropertyCondition]::new($automation::NameProperty, '作品')
    $items = $results.FindAll($descendants, $itemType)
    $pieceIndex = 0
    while ($pieceIndex -lt $items.Count -and -not $items[$pieceIndex].FindFirst($descendants, $pieceBadge)) { $pieceIndex++ }
    if ($pieceIndex -ge $items.Count) { throw '搜索结果未包含可打开的作品。' }
    $point = $items[$pieceIndex].GetClickablePoint()
    $hit = $automation::FromPoint($point)
    if ($hit.Current.ProcessId -ne $proc.Id) { throw '搜索结果被其他窗口遮挡。' }
    $previousCursor = [Windows.Forms.Cursor]::Position
    try {
        [Windows.Forms.Cursor]::Position = [Drawing.Point]::new([int]$point.X, [int]$point.Y)
        [AtelierVerify.Native]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [AtelierVerify.Native]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    } finally { [Windows.Forms.Cursor]::Position = $previousCursor }
    $null = Wait-For $proc { Find-Id $win 'AtelierLightboxClose' } '从作品搜索结果进入详情'
    Invoke-Id $proc $win 'AtelierLightboxClose'
    $valPat.SetValue('')
    Start-Sleep -Milliseconds 200
    Invoke-Id $proc $win 'RouteExhibition'
    Start-Sleep -Milliseconds 400

    Invoke-Id $proc $win 'AtelierThemeToggle'
    Start-Sleep -Milliseconds 1200
    $captured.Add((Save-Shot $hwnd '09-starlight-theme-1280.png'))
} finally {
    Stop-Atelier $proc
}

# 2. 1920x1080 宽屏展厅验收
$proc, $win, $hwnd = Start-Atelier @('--atelier', '--dir', $dataset, '--width', '1920', '--height', '1080') $profileRoot
try {
    $null = Wait-For $proc { Find-Id $win 'AtelierHeroOpen' } '1920 Hero'
    Start-Sleep -Milliseconds 1800
    $captured.Add((Save-Shot $hwnd '10-exhibition-1920.png'))
} finally {
    Stop-Atelier $proc
}

Write-Host "ATELIER_RUN=$runRoot"
$captured | ForEach-Object { Write-Host "SHOT=$_" }
