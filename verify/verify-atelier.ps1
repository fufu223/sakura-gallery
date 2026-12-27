#requires -Version 5.1
<#
.SYNOPSIS
在 Windows 桌面运行画集艺术室原型（--atelier）并截取多路由、双外观与 1280×800 / 1920×1080 实机截图。
.PARAMETER Dataset
指定含系列、画师和 orange_eyes 标签的画集测试数据目录。
.PARAMETER NovelBooks
指定含两本 EPUB 的样本目录，其中至少一本有多章。脚本使用副本测试书架和续读。
.PARAMETER NovelImportUrl
在文库回归中从该作品页在线导入一本 EPUB。
.PARAMETER NovelOnly
只运行文库回归，可指定 NovelBooks 测试已有 EPUB，或使用 NovelStress 自动生成大章节。
.PARAMETER NovelStress
在隔离目录创建长章节和插画样书，验证虚拟化、章末定位和续读。
#>
[CmdletBinding(DefaultParameterSetName = 'Gallery')]
param(
    [Parameter(ParameterSetName = 'Gallery', Mandatory)]
    [string] $Dataset,
    [Parameter(ParameterSetName = 'Novels', Mandatory)]
    [string] $NovelBooks,
    [Parameter(ParameterSetName = 'Novels')]
    [string] $NovelImportUrl,
    [Parameter(ParameterSetName = 'Stress', Mandatory)]
    [switch] $NovelStress,
    [Parameter(ParameterSetName = 'Stress', Mandatory)]
    [Parameter(ParameterSetName = 'Novels', Mandatory)]
    [switch] $NovelOnly,
    [Parameter(ParameterSetName = 'Bgm', Mandatory)]
    [switch] $BgmOnly,
    [Parameter(ParameterSetName = 'Anime', Mandatory)]
    [switch] $AnimeOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repoRoot 'dist\atelier\映集.exe'
if (-not [IO.File]::Exists($exe)) { throw "找不到发布程序 $exe，请先执行 scripts/gallery.ps1 -Build。" }
if ($NovelBooks) {
    if (-not (Test-Path -LiteralPath $NovelBooks -PathType Container)) { throw "找不到 EPUB 目录：$NovelBooks" }
    $NovelBooks = (Get-Item -LiteralPath $NovelBooks).FullName
} elseif (-not $NovelOnly -and -not $BgmOnly -and -not $AnimeOnly) {
    if (-not (Test-Path -LiteralPath $Dataset -PathType Container)) { throw "找不到测试图库目录：$Dataset" }
    $Dataset = (Get-Item -LiteralPath $Dataset).FullName
}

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
        [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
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
    $psi.Arguments = ($AppArgs | ForEach-Object { if ($_ -match '\s') { '"' + ($_ -replace '(\\+)\z', '$1$1') + '"' } else { $_ } }) -join ' '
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

function Wait-Chapter($Proc, $Win, [int]$Chapter) {
    $null = Wait-For $Proc {
        $count = Find-Id $Win 'AtelierNovelChapterCount'
        $saved = Find-Id $Win 'AtelierNovelSavedProgress'
        if ($count -and $count.Current.Name -like "第 $Chapter / *" -and $saved -and $saved.Current.Name -eq '已保存阅读进度') { $saved }
    } "正文和进度已保存（第 $Chapter 章）"
}

# Build deterministic EPUBs with a long first chapter and an illustrated second chapter.
function New-StressBooks {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $folder = (New-Item -ItemType Directory -Path (Join-Path $runRoot 'stress-source')).FullName
    $longText = [Text.StringBuilder]::new('<p>首屏标记</p>')
    for ($n = 1; $n -le 6500; $n++) {
        $null = $longText.Append("<p>第 $n 段。雨停的时候，读者翻开了下一页。</p>")
        if ($n % 300 -eq 0) { $null = $longText.Append('<img src="art.jpg" alt="章间插画"/>') }
    }
    $null = $longText.Append('<p>').Append(('这是一段连续的正文。' * 160000)).Append('</p><p>长章末尾标记</p>')
    foreach ($title in 'A 长章样书', 'B 短篇样书') {
        $zip = [IO.Compression.ZipFile]::Open((Join-Path $folder "$title.epub"), [IO.Compression.ZipArchiveMode]::Create)
        try {
            $first = if ($title.StartsWith('A')) { $longText.ToString() } else { '<p>短篇正文</p>' }
            $entries = [ordered]@{
                'mimetype' = 'application/epub+zip'
                'META-INF/container.xml' = '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'
                'book.opf' = "<package xmlns='http://www.idpf.org/2007/opf' version='3.0' unique-identifier='id'><metadata xmlns:dc='http://purl.org/dc/elements/1.1/'><dc:identifier id='id'>$title</dc:identifier><dc:title>$title</dc:title><dc:language>zh</dc:language></metadata><manifest><item id='c1' href='1.xhtml' media-type='application/xhtml+xml'/><item id='c2' href='2.xhtml' media-type='application/xhtml+xml'/><item id='img' href='art.jpg' properties='cover-image' media-type='image/jpeg'/></manifest><spine><itemref idref='c1'/><itemref idref='c2'/></spine></package>"
                '1.xhtml' = "<html xmlns='http://www.w3.org/1999/xhtml'><head><title>雨停之前</title></head><body><h1>雨停之前</h1>$first</body></html>"
                '2.xhtml' = "<html xmlns='http://www.w3.org/1999/xhtml'><head><title>放晴</title></head><body><h1>放晴</h1><img src='art.jpg' alt='清晨'/><p>第二章正文。</p></body></html>"
            }
            foreach ($key in $entries.Keys) {
                $stream = $zip.CreateEntry($key, [IO.Compression.CompressionLevel]::NoCompression).Open()
                try {
                    $bytes = [Text.Encoding]::UTF8.GetBytes($entries[$key]); $stream.Write($bytes, 0, $bytes.Length)
                } finally { $stream.Dispose() }
            }
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $repoRoot 'src\Assets\Frames\novel-dusk.jpg'), 'art.jpg')
        } finally { $zip.Dispose() }
    }
    return $folder
}

function Test-NovelShelf {
    $source = if ($NovelStress) { New-StressBooks } else { $NovelBooks }
    $books = @(Get-ChildItem -LiteralPath $source -File -Filter '*.epub')
    if ($books.Count -ne 2) { throw '-NovelBooks 应包含两本 EPUB，其中至少一本有多章。' }
    $emptyGallery = Join-Path $runRoot 'empty-gallery'
    $shelf = Join-Path $runRoot 'epub'
    $null = New-Item -ItemType Directory -Path $emptyGallery, $shelf
    $settings = Join-Path $profileRoot 'atelier.json'
    $argsList = @('--atelier', '--dir', $emptyGallery, '--width', '1280', '--height', '800')
    $proc, $win, $hwnd = Start-Atelier $argsList $profileRoot
    try {
        Invoke-Id $proc $win 'RailNovelBtn'
        $null = Wait-For $proc {
            $summary = Find-Id $win 'AtelierNovelSummary'
            if ($summary -and $summary.Current.Name -eq '0 本 EPUB · 本地书架') { $summary }
        } '空配置文库入口'
    } finally { Stop-Atelier $proc }

    foreach ($book in $books) { Copy-Item -LiteralPath $book.FullName -Destination $shelf }
    $before = @(Get-ChildItem -LiteralPath $shelf -File | Get-FileHash | ForEach-Object Hash)
    # 预置目录模拟上次选择，在隔离目录验证书架及续读，避免原生文件夹对话框依赖桌面焦点。
    @{ NovelDirectory = $shelf; LightTheme = $true } | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding UTF8
    $proc, $win, $hwnd = Start-Atelier $argsList $profileRoot
    try {
        Invoke-Id $proc $win 'RailNovelBtn'
        $cardId = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'AtelierNovelBook')
        $cards = Wait-For $proc {
            $items = $win.FindAll($descendants, $cardId)
            if ($items.Count -eq 2) { ,$items }
        } '两本 EPUB 书卡'
        $captured.Add((Save-Shot $hwnd '11-novel-shelf-sky.png'))
        $titles = @($cards | ForEach-Object { $_.Current.Name })
        $search = Find-Id $win 'AtelierNovelSearch'
        $searchValue = $search.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $searchValue.SetValue('no-book-'+$runId)
        $null = Wait-For $proc {
            $summary = Find-Id $win 'AtelierNovelSummary'
            if ($summary -and $summary.Current.Name -eq '找到 0 / 2 本') { $summary }
        } '书名和作者筛选'
        $searchValue.SetValue('')
        Invoke-Id $proc $win 'AtelierNovelFavoriteEdit'
        $group = Wait-For $proc { Find-Id $win 'AtelierNovelGroupInput' } '输入珍藏分组'
        $group.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('想重读')
        Invoke-Id $proc $win 'AtelierNovelFavoriteSave'
        Invoke-Id $proc $win 'AtelierNovelFavorites'
        $null = Wait-For $proc {
            $heading = Find-Id $win 'AtelierNovelGroupTitle'
            if ($heading -and $heading.Current.Name -eq '想重读') { Find-Id $win 'AtelierNovelFavoriteBook' }
        } '珍藏分组及封面墙'
        $captured.Add((Save-Shot $hwnd '14-novel-favorites.png'))
        Invoke-Id $proc $win 'AtelierNovelSea'
        $multiTitle = $null
        $card = Wait-For $proc {
            $items = $win.FindAll($descendants, $cardId)
            if ($items.Count -ge 1) { $items[0] }
        } '第一张书卡'
        $title = $card.Current.Name
        $openTimer = [Diagnostics.Stopwatch]::StartNew()
        $card.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        if ($NovelStress) {
            $null = Wait-For $proc { Find-Id $win 'AtelierNovelReaderText' } '长章首屏正文' 10
            Write-Host "NOVEL_FIRST_VISIBLE_MS=$($openTimer.ElapsedMilliseconds)"
        }
        Wait-Chapter $proc $win 1
        if ($NovelStress) {
            $textId = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'AtelierNovelReaderText')
            $body = Find-Id $win 'AtelierNovelReadingBody'
            $realized = $body.FindAll($descendants, $textId).Count
            if ($realized -le 0 -or $realized -ge 100) { throw "长章首屏正文控件数量异常：$realized" }
            Write-Host "NOVEL_FIRST_REALIZED=$realized"
            $scroller = Find-Id $win 'AtelierNovelReadingScroll'
            if (-not $scroller) { $scroller = $body }
            $scroll = $scroller.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            $scroll.SetScrollPercent(-1, 100)
            $lastText = [Windows.Automation.PropertyCondition]::new($automation::NameProperty, '长章末尾标记')
            $null = Wait-For $proc {
                $end = $body.FindFirst($descendants, $lastText)
                if ($end -and -not $end.Current.IsOffscreen) { $end }
            } '从虚拟化长章跳到最后一个段落'
            Invoke-Id $proc $win 'AtelierNovelBack'
            $null = Wait-For $proc { Find-Id $win 'AtelierNovelRecentOpen' } '离开长章后生成续读卡'
            Invoke-Id $proc $win 'AtelierNovelRecentOpen'
            Wait-Chapter $proc $win 1
            $null = Wait-For $proc {
                $end = $win.FindFirst($descendants, $lastText)
                if ($end -and -not $end.Current.IsOffscreen) { $end }
            } '重新打开恢复到长章末段'
            Write-Host 'NOVEL_VIRTUAL_RESTORE=PASS'
        }
        $next = Find-Id $win 'AtelierNovelNext'
        if ($next.Current.IsEnabled) {
            $multiTitle = $title
            Invoke-Id $proc $win 'AtelierNovelNext'
            Wait-Chapter $proc $win 2
            Invoke-Id $proc $win 'AtelierNovelFocusMode'
            Invoke-Id $proc $win 'AtelierNovelSettings'
            $size = Wait-For $proc { Find-Id $win 'AtelierNovelFontSize' } '字号滑块'
            $size.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).SetValue(22)
            Invoke-Id $proc $win 'AtelierNovelSettings'
            Invoke-Id $proc $win 'AtelierNovelIndex'
            $null = Wait-For $proc { Find-Id $win 'AtelierNovelChapters' } '重新显示章节目录'
            $zoom = Find-Id $win 'AtelierNovelZoom'
            if ($zoom) {
                Invoke-Id $proc $win 'AtelierNovelZoom'
                Invoke-Id $proc $win 'AtelierNovelCloseZoom'
                Write-Host 'NOVEL_ILLUSTRATION=PASS'
            }
            $captured.Add((Save-Shot $hwnd '12-novel-reading-sky.png'))
            Invoke-Id $proc $win 'AtelierNovelSettings'
            $null = Wait-For $proc { Find-Id $win 'AtelierNovelThemeNight' } '阅读器独立星夜按钮'
            Invoke-Id $proc $win 'AtelierNovelThemeNight'
            Invoke-Id $proc $win 'AtelierNovelSettings'
            Start-Sleep -Milliseconds 350
            $captured.Add((Save-Shot $hwnd '13-novel-reading-starlight.png'))
            Invoke-Id $proc $win 'AtelierThemeToggle'
            Start-Sleep -Milliseconds 300
        }
        Invoke-Id $proc $win 'AtelierNovelBack'
        if (-not $multiTitle) { throw '样本没有可切换章节的 EPUB。' }
        Invoke-Id $proc $win 'RailGalleryBtn'
        $null = Wait-For $proc { Find-Id $win 'AtelierPickFolder' } '返回画集空态'
        Invoke-Id $proc $win 'RailNovelBtn'
        $null = Wait-For $proc { Find-Id $win 'AtelierNovelRecentOpen' } '再次进入书架并显示续读入口'
        Start-Sleep -Milliseconds 350
        $captured.Add((Save-Shot $hwnd '15-novel-recent-starlight.png'))
    } finally { Stop-Atelier $proc }

    $proc, $win, $hwnd = Start-Atelier $argsList $profileRoot
    try {
        Invoke-Id $proc $win 'RailNovelBtn'
        $name = [Windows.Automation.PropertyCondition]::new($automation::NameProperty, $multiTitle)
        $query = [Windows.Automation.AndCondition]::new($cardId, $name)
        $card = Wait-For $proc { $win.FindFirst($descendants, $query) } '重启恢复文库目录'
        $card.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Chapter $proc $win 2
        $savedCfg = Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
        if ($savedCfg.NovelSettings.NightMode -ne $true) { throw '阅读器独立星夜外观未持久化。' }
        Invoke-Id $proc $win 'AtelierNovelSettings'
        $size = Wait-For $proc { Find-Id $win 'AtelierNovelFontSize' } '重启恢复字号设置'
        if ($size.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).Current.Value -ne 22) { throw '字号未持久化。' }
        Invoke-Id $proc $win 'AtelierNovelThemePaper'
        Invoke-Id $proc $win 'AtelierNovelSettings'
        Invoke-Id $proc $win 'AtelierNovelPrevious'
        Wait-Chapter $proc $win 1
        Invoke-Id $proc $win 'AtelierNovelBack'
        Invoke-Id $proc $win 'AtelierNovelFavorites'
        $null = Wait-For $proc {
            $heading = Find-Id $win 'AtelierNovelGroupTitle'
            if ($heading -and $heading.Current.Name -eq '想重读') { $heading }
        } '重启保留珍藏及分组'
        Invoke-Id $proc $win 'AtelierNovelFavoriteEdit'
        Invoke-Id $proc $win 'AtelierNovelFavoriteRemove'
        $null = Wait-For $proc {
            $summary = Find-Id $win 'AtelierNovelSummary'
            if ($summary -and $summary.Current.Name -eq '珍藏 0 本') { $summary }
        } '移出珍藏后清空封面墙'
        Invoke-Id $proc $win 'AtelierNovelSea'
        if ($NovelImportUrl) {
            Invoke-Id $proc $win 'AtelierNovelImportTools'
            $address = Wait-For $proc { Find-Id $win 'AtelierNovelAddress' } '作品页地址输入框'
            $address.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($NovelImportUrl)
            Invoke-Id $proc $win 'AtelierNovelFetch'
            $null = Wait-For $proc {
                $progress = Find-Id $win 'AtelierNovelProgress'
                if ($progress.Current.Name -like '导入失败：*') { throw $progress.Current.Name }
                if ($progress.Current.Name -like '已收入书架：*') { $progress }
            } '在线作品导入 EPUB' 180
            $managed = Join-Path $profileRoot 'novels\epub'
            if (@(Get-ChildItem -LiteralPath $managed -File -Filter '*.epub').Count -ne 1) { throw '托管目录未生成 EPUB。' }
        }
    } finally { Stop-Atelier $proc }
    $after = @(Get-ChildItem -LiteralPath $shelf -File -Filter '*.epub' | Get-FileHash | ForEach-Object Hash)
    if (@($before | Where-Object { $_ -notin $after }).Count -gt 0) { throw '已有 EPUB 内容发生变化。' }
    $managed = Join-Path $profileRoot 'novels\epub'
    if (-not (Test-Path -LiteralPath $managed -PathType Container)) { throw '托管 EPUB 目录未创建。' }
    Write-Host 'NOVELS=PASS'
}

function New-WavWithInfo([string]$Path, [double]$Seconds, [double]$Freq, [hashtable]$Info) {
    $sr = 22050
    $samples = [int]($sr * $Seconds)
    $dataBytes = $samples * 2
    $infoMs = [IO.MemoryStream]::new()
    $infoBw = [IO.BinaryWriter]::new($infoMs)
    $infoBw.Write([Text.Encoding]::ASCII.GetBytes('INFO'))
    foreach ($key in $Info.Keys) {
        $valBytes = [Text.Encoding]::UTF8.GetBytes([string]$Info[$key] + "`0")
        $infoBw.Write([Text.Encoding]::ASCII.GetBytes($key))
        $infoBw.Write([uint32]$valBytes.Length)
        $infoBw.Write($valBytes)
        if ($valBytes.Length -band 1) { $infoBw.Write([byte]0) }
    }
    $infoBytes = $infoMs.ToArray()
    $totalSize = 4 + 24 + 8 + $dataBytes + 8 + $infoBytes.Length
    $fs = [IO.File]::Create($Path)
    $bw = [IO.BinaryWriter]::new($fs)
    try {
        $bw.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
        $bw.Write([uint32]$totalSize)
        $bw.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
        $bw.Write([Text.Encoding]::ASCII.GetBytes('fmt '))
        $bw.Write([uint32]16)
        $bw.Write([uint16]1)
        $bw.Write([uint16]1)
        $bw.Write([uint32]$sr)
        $bw.Write([uint32]($sr * 2))
        $bw.Write([uint16]2)
        $bw.Write([uint16]16)
        $bw.Write([Text.Encoding]::ASCII.GetBytes('data'))
        $bw.Write([uint32]$dataBytes)
        for ($i = 0; $i -lt $samples; $i++) {
            $env = [Math]::Min(1.0, [Math]::Min($i / 1000.0, ($samples - $i) / 1000.0))
            $pcm = [int16]([Math]::Sin(2 * [Math]::PI * $Freq * $i / $sr) * 4000 * $env)
            $bw.Write($pcm)
        }
        $bw.Write([Text.Encoding]::ASCII.GetBytes('LIST'))
        $bw.Write([uint32]$infoBytes.Length)
        $bw.Write($infoBytes)
    } finally {
        $bw.Dispose()
        $fs.Dispose()
        $infoBw.Dispose()
        $infoMs.Dispose()
    }
}

function Test-BgmShelf {
    $emptyGallery = Join-Path $runRoot 'empty-gallery'
    $bgmRoot = Join-Path $runRoot 'bgm-source'
    $alb1 = Join-Path $bgmRoot '01_Frieren_OST'
    $alb2 = Join-Path $bgmRoot '02_Rain_Platform'
    $alb3 = Join-Path $bgmRoot '03_Sakura_Piano'
    $null = New-Item -ItemType Directory -Force -Path $emptyGallery, $alb1, $alb2, $alb3

    # 合成带真实 LIST/INFO 标签、封面与三语 LRC 的只读样本目录
    New-WavWithInfo (Join-Path $alb1 '01 Journey of a Thousand Years.wav') 18 261.63 @{
        INAM = 'Journey of a Thousand Years'; IART = 'Evan Call'; IPRD = 'Frieren Original Soundtrack'; ICRD = '2024'; IGNR = '深夜阅读 OST'; ITRK = '1'; IENG = 'Evan Call'; ICOP = 'TOHO animation'
    }
    New-WavWithInfo (Join-Path $alb1 '02 Blue Moon Weed.wav') 14 329.63 @{
        INAM = 'Blue Moon Weed'; IART = 'Evan Call'; IPRD = 'Frieren Original Soundtrack'; ICRD = '2024'; IGNR = '治愈日常 OST'; ITRK = '2'; IENG = 'Evan Call'; ICOP = 'TOHO animation'
    }
    Set-Content -LiteralPath (Join-Path $alb1 '01 Journey of a Thousand Years.lrc') -Encoding UTF8 -Value @(
        '[00:00.00]蒼い星屑が　古びた石の門を照らす',
        '[00:00.00]Aoi hoshikuzu ga furubita ishi no mon o terasu',
        '[00:00.00]苍蓝的星屑 映亮了古老的石门',
        '[00:05.00]千年の旅路も　君の声があれば短い',
        '[00:05.00]Sennen no tabiji mo kimi no koe ga areba mijikai',
        '[00:05.00]纵使千年旅途 只要有你的声音便觉得短暂',
        '[00:10.00]ページをめくる音　静かに夜へ溶けてゆく',
        '[00:10.00]Peeji o mekuru oto shizuka ni yoru e tokete yuku',
        '[00:10.00]轻翻书页的声响 悄然融进了夜色之中'
    )
    Set-Content -LiteralPath (Join-Path $alb1 'liner.txt') -Encoding UTF8 -Value '融合凯尔特竖琴、木笛与弦乐群，展现跨越千年的温柔旅途。'

    New-WavWithInfo (Join-Path $alb2 '01 Platform 4 in Drizzle.wav') 15 293.66 @{
        INAM = 'Platform 4 in Drizzle'; IART = 'RADWIMPS'; IPRD = '雨上がりのホーム'; ICRD = '2023'; IGNR = '雨夜独白 Piano'; ITRK = '1'; IENG = 'RADWIMPS'; ICOP = 'FlyingDog'
    }
    New-WavWithInfo (Join-Path $alb3 '01 After-School Upright.wav') 15 392.00 @{
        INAM = 'After-School Upright'; IART = '麻枝准'; IPRD = '放課後ピアノ · 桜風の音楽室'; ICRD = '2022'; IGNR = '樱风午后 Piano'; ITRK = '1'; IENG = '麻枝准'; ICOP = 'Key Sounds'
    }

    $protoAssets = Join-Path $PSScriptRoot 'runs\bgm-prototype\assets'
    $fallbackCover = Join-Path $repoRoot 'src\Assets\Frames\novel-dusk.jpg'
    $c1 = if (Test-Path (Join-Path $protoAssets 'cover-frieren.jpg')) { Join-Path $protoAssets 'cover-frieren.jpg' } else { $fallbackCover }
    $c2 = if (Test-Path (Join-Path $protoAssets 'cover-rain.jpg')) { Join-Path $protoAssets 'cover-rain.jpg' } else { $fallbackCover }
    $c3 = if (Test-Path (Join-Path $protoAssets 'cover-classroom.jpg')) { Join-Path $protoAssets 'cover-classroom.jpg' } else { $fallbackCover }
    Copy-Item -LiteralPath $c1 -Destination (Join-Path $alb1 'cover.jpg')
    Copy-Item -LiteralPath $c2 -Destination (Join-Path $alb2 'cover.jpg')
    Copy-Item -LiteralPath $c3 -Destination (Join-Path $alb3 'cover.jpg')

    $before = @(Get-ChildItem -LiteralPath $bgmRoot -Recurse -File | Sort-Object FullName | Get-FileHash | ForEach-Object Hash)
    $settings = Join-Path $profileRoot 'atelier.json'
    $argsList = @('--atelier', '--dir', $emptyGallery, '--width', '1280', '--height', '800')

    # 1. 空配置进入原声唱片馆显示空态
    $proc, $win, $hwnd = Start-Atelier $argsList $profileRoot
    try {
        Invoke-Id $proc $win 'RailAudioBtn'
        $null = Wait-For $proc {
            $summary = Find-Id $win 'AtelierBgmSummary'
            $pick = Find-Id $win 'AtelierBgmPickFolder'
            if ($summary -and $summary.Current.Name -eq '0 张原声辑 · 原声唱片架' -and $pick) { $pick }
        } '空配置原声空态'
    } finally { Stop-Atelier $proc }

    # 2. 预置 Audio.Directory 验收方案 A 唱片架、歌词抽屉、A-B、星夜与跨馆伴读胶囊
    @{ LightTheme = $true; Audio = @{ Directory = $bgmRoot; Volume = 60; Muted = $true; PlayMode = 0 } } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $settings -Encoding UTF8
    $proc, $win, $hwnd = Start-Atelier $argsList $profileRoot
    try {
        Invoke-Id $proc $win 'RailAudioBtn'
        $null = Wait-For $proc {
            $summary = Find-Id $win 'AtelierBgmSummary'
            if ($summary -and $summary.Current.Name -eq '3 张原声辑 · 4 首精选') { Find-Id $win 'AtelierBgmHeroPlay' }
        } '三张原声辑加载完成'
        Start-Sleep -Milliseconds 1200
        $captured.Add((Save-Shot $hwnd '15-bgm-shelf-sky.png'))

        # 播放 + A-B 循环标记 + 搜索过滤 + 珍藏歌单与作曲家路由
        Invoke-Id $proc $win 'AtelierBgmHeroPlay'
        Start-Sleep -Milliseconds 600
        Invoke-Id $proc $win 'AtelierBgmAbBtn'
        Start-Sleep -Milliseconds 250
        Invoke-Id $proc $win 'AtelierBgmLyricsBtn'
        $null = Wait-For $proc { Find-Id $win 'AtelierBgmDrawerClose' } '打开三语歌词与小册子抽屉'
        Invoke-Id $proc $win 'AtelierBgmDrawerClose'

        $search = Find-Id $win 'AtelierBgmSearch'
        $sv = $search.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $sv.SetValue('Drizzle')
        $null = Wait-For $proc {
            $summary = Find-Id $win 'AtelierBgmSummary'
            if ($summary -and $summary.Current.Name -eq '筛选：Drizzle') { $summary }
        } '原声实时搜索过滤'
        $sv.SetValue('')
        Start-Sleep -Milliseconds 300

        Invoke-Id $proc $win 'AtelierBgmComposers'
        Start-Sleep -Milliseconds 350
        Invoke-Id $proc $win 'AtelierBgmShelf'
        Start-Sleep -Milliseconds 350

        # 星夜深色外观截图
        Invoke-Id $proc $win 'AtelierThemeToggle'
        Start-Sleep -Milliseconds 800
        $captured.Add((Save-Shot $hwnd '16-bgm-shelf-starlight.png'))

        # 切到轻小说文库验收跨馆伴读灵动胶囊
        Invoke-Id $proc $win 'AtelierThemeToggle'
        Start-Sleep -Milliseconds 400
        Invoke-Id $proc $win 'RailNovelBtn'
        $null = Wait-For $proc { Find-Id $win 'AtelierBgmCompExpand' } '跨馆伴读灵动胶囊可见'
        Start-Sleep -Milliseconds 800
        $captured.Add((Save-Shot $hwnd '17-bgm-companion.png'))
    } finally { Stop-Atelier $proc }

    # 验证只读边界：原目录所有文件哈希未发生变化
    $after = @(Get-ChildItem -LiteralPath $bgmRoot -Recurse -File | Sort-Object FullName | Get-FileHash | ForEach-Object Hash)
    if (($before -join ',') -ne ($after -join ',')) { throw '原声只读目录文件发生意外变动。' }
    Write-Host 'BGM=PASS'
}

function Test-AnimeHall {
    $emptyGallery = Join-Path $runRoot 'empty-gallery'
    $null = New-Item -ItemType Directory -Force -Path $emptyGallery

    # 寻找空闲本地端口启动离线 Bangumi + MacCMS + Kazumi + 弹幕模拟服务
    $listenerTmp = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listenerTmp.Start()
    $port = ([Net.IPEndPoint]$listenerTmp.LocalEndpoint).Port
    $listenerTmp.Stop()
    $baseUrl = "http://127.0.0.1:$port"

    $assetDir = Join-Path $PSScriptRoot 'runs\anime-prototype\assets'
    $fallbackImg = Join-Path $repoRoot 'src\Assets\Frames\novel-dusk.jpg'

    # 监听器在独立运行空间接单。慢响应分别交给验收线程放行，不阻塞接单循环，也不靠固定睡眠碰时序。
    $weakTitle = '深夜霓虹脉冲'
    $slowEpisodes = [Threading.Tasks.TaskCompletionSource[object]]::new()
    $slowSource = [Threading.Tasks.TaskCompletionSource[object]]::new()
    $mockScript = {
        param($http, $url, $assets, $fallback, $weakTitle, $slowEpisodes, $slowSource)
        $ErrorActionPreference = 'Stop'
        $firstPageReads = 0
        $nextPageReads = 0
        function Send-Json($res, [string]$json, $pending = $null) {
            $bytes = [Text.Encoding]::UTF8.GetBytes($json)
            $res.ContentType = 'application/json; charset=utf-8'
            $res.ContentLength64 = $bytes.Length
            if ($pending) {
                $pending.SetResult(@{ Response = $res; Body = $bytes })
                return
            }
            $res.Close($bytes, $false)
        }
        try {
            while ($http.IsListening) {
                $ctx = $http.GetContext()
                $req = $ctx.Request
                $res = $ctx.Response
                $path = $req.Url.AbsolutePath
                if ($path.StartsWith('/img/')) {
                    $name = [IO.Path]::GetFileName($path)
                    $file = Join-Path $assets $name
                    if (-not (Test-Path -LiteralPath $file)) { $file = $fallback }
                    $bytes = [IO.File]::ReadAllBytes($file)
                    $res.ContentType = 'image/jpeg'
                    $res.ContentLength64 = $bytes.Length
                    $res.OutputStream.Write($bytes, 0, $bytes.Length)
                    $res.Close()
                    continue
                }
                if ($path -eq '/player/preview.html') {
                    $img = "$url/img/still-skybridge.jpg"
                    $html = "<!doctype html><html><body style='margin:0;background:#070910;overflow:hidden;position:relative;height:100vh;width:100vw;font-family:sans-serif;'><img src='$img' style='width:100%;height:100%;object-fit:cover;'/><div style='position:absolute;top:24%;left:22%;color:#FFF;font-size:20px;font-weight:700;text-shadow:0 2px 6px #000;'>这段空镜太美了</div><div style='position:absolute;top:42%;right:16%;color:#FFE8A3;font-size:20px;font-weight:700;text-shadow:0 2px 6px #000;'>极光线路秒加载 1080P</div><div style='position:absolute;bottom:18px;left:18px;right:18px;color:#FFF;font-size:13px;background:rgba(7,9,16,0.72);padding:8px 14px;border-radius:6px;'>08:14 / 24:10 · 正在通过 WebView2 多源放映</div></body></html>"
                    $bytes = [Text.Encoding]::UTF8.GetBytes($html)
                    $res.ContentType = 'text/html; charset=utf-8'
                    $res.ContentLength64 = $bytes.Length
                    $res.OutputStream.Write($bytes, 0, $bytes.Length)
                    $res.Close()
                    continue
                }
                if ($path -eq '/calendar') {
                    $todayId = [int][DateTime]::Now.DayOfWeek
                    if ($todayId -eq 0) { $todayId = 7 }
                    $json = "[{`"weekday`":{`"id`":$todayId},`"items`":[" +
                        "{`"id`":1001,`"name_cn`":`"葬送的芙莉莲`",`"air_date`":`"2024-01-12`",`"eps`":12,`"badge`":`"更新至 05`",`"summary`":`"跨越千年的旅途，在晚风与星光里重新认识告别。`",`"rating`":{`"score`":9.6},`"images`":{`"large`":`"$url/img/poster-frieren.jpg`",`"landscape`":`"$url/img/still-skybridge.jpg`"}}," +
                        "{`"id`":1002,`"name_cn`":`"雨暮站台短篇集`",`"air_date`":`"2024-04-08`",`"eps`":6,`"badge`":`"更新至 04`",`"summary`":`"细雨停靠的郊区电车站，藏着关于青春的六段独白。`",`"rating`":{`"score`":8.9},`"images`":{`"large`":`"$url/img/poster-rain.jpg`",`"landscape`":`"$url/img/poster-rain.jpg`"}}," +
                        "{`"id`":1003,`"name_cn`":`"星海天台与夏风`",`"air_date`":`"2024-07-06`",`"eps`":12,`"badge`":`"更新至 08`",`"summary`":`"盛夏积雨云下的天台约定，与一首尚未写完的歌。`",`"rating`":{`"score`":9.2},`"images`":{`"large`":`"$url/img/poster-classroom.jpg`",`"landscape`":`"$url/img/still-rooftop.jpg`"}}," +
                        "{`"id`":1004,`"name_cn`":`"紫罗兰书信馆`",`"air_date`":`"2023-10-01`",`"eps`":13,`"badge`":`"已完结`",`"summary`":`"替人书写未曾出口的心意，在光影里学会理解爱。`",`"rating`":{`"score`":9.7},`"images`":{`"large`":`"$url/img/poster-dusk.jpg`",`"landscape`":`"$url/img/poster-dusk.jpg`"}}," +
                        "{`"id`":1005,`"name_cn`":`"深夜霓虹脉冲`",`"air_date`":`"2025-01-05`",`"eps`":12,`"badge`":`"更新至 02`",`"summary`":`"雨后两点的东京暗巷，电光交错的赛博追逐。`",`"rating`":{`"score`":8.7},`"images`":{`"large`":`"$url/img/poster-neon.jpg`",`"landscape`":`"$url/img/poster-neon.jpg`"}}" +
                        "]}]"
                    Send-Json $res $json; continue
                }
                if ($path -eq '/v0/search/subjects') {
                    $reader = [IO.StreamReader]::new($req.InputStream, [Text.Encoding]::UTF8)
                    try { $query = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                    if ($query.filter.tag -contains '奇幻') {
                        $offset = [int]$req.QueryString['offset']
                        if ($offset -eq 0) {
                            $firstPageReads++
                            if ($firstPageReads -eq 2) { $res.StatusCode = 400; $res.Close(); continue }
                            # 首次响应一条无标题，刷新成功时补回。下一页仍应从服务端第 20 个槽位开始。
                            $rows = @(1..20 | ForEach-Object { @{ id = 2000 + $_; name_cn = "试映 $_" } })
                            if ($firstPageReads -eq 1) { $rows[19].name_cn = '' }
                        } elseif ($offset -eq 20) {
                            $nextPageReads++
                            if ($nextPageReads -le 2) { $res.StatusCode = 503; $res.Close(); continue }
                            $rows = @(21..24 | ForEach-Object { @{ id = 2000 + $_; name_cn = "试映 $_" } })
                        } else {
                            $res.StatusCode = 400; $res.Close(); continue
                        }
                        Send-Json $res (@{ total = 24; data = $rows } | ConvertTo-Json -Depth 4 -Compress)
                        continue
                    }
                    $json = "{`"data`":[" +
                        "{`"id`":1001,`"name_cn`":`"葬送的芙莉莲`",`"date`":`"2024-01-12`",`"total_episodes`":12,`"summary`":`"跨越千年的旅途，在晚风与星光里重新认识告别。`",`"rating`":{`"score`":9.6},`"image`":`"$url/img/poster-frieren.jpg`",`"images`":{`"large`":`"$url/img/poster-frieren.jpg`",`"landscape`":`"$url/img/still-skybridge.jpg`"}}," +
                        "{`"id`":1002,`"name_cn`":`"雨暮站台短篇集`",`"date`":`"2024-04-08`",`"total_episodes`":6,`"summary`":`"细雨停靠的郊区电车站，藏着关于青春的六段独白。`",`"rating`":{`"score`":8.9},`"image`":`"$url/img/poster-rain.jpg`",`"images`":{`"large`":`"$url/img/poster-rain.jpg`",`"landscape`":`"$url/img/poster-rain.jpg`"}}," +
                        "{`"id`":1003,`"name_cn`":`"星海天台与夏风`",`"date`":`"2024-07-06`",`"total_episodes`":12,`"summary`":`"盛夏积雨云下的天台约定，与一首尚未写完的歌。`",`"rating`":{`"score`":9.2},`"image`":`"$url/img/poster-classroom.jpg`",`"images`":{`"large`":`"$url/img/poster-classroom.jpg`",`"landscape`":`"$url/img/still-rooftop.jpg`"}}," +
                        "{`"id`":1004,`"name_cn`":`"紫罗兰书信馆`",`"date`":`"2023-10-01`",`"total_episodes`":13,`"summary`":`"替人书写未曾出口的心意，在光影里学会理解爱。`",`"rating`":{`"score`":9.7},`"image`":`"$url/img/poster-dusk.jpg`",`"images`":{`"large`":`"$url/img/poster-dusk.jpg`",`"landscape`":`"$url/img/poster-dusk.jpg`"}}," +
                        "{`"id`":1005,`"name_cn`":`"深夜霓虹脉冲`",`"date`":`"2025-01-05`",`"total_episodes`":12,`"summary`":`"雨后两点的东京暗巷，电光交错的赛博追逐。`",`"rating`":{`"score`":8.7},`"image`":`"$url/img/poster-neon.jpg`",`"images`":{`"large`":`"$url/img/poster-neon.jpg`",`"landscape`":`"$url/img/poster-neon.jpg`"}}" +
                        "]}"
                    Send-Json $res $json; continue
                }
                if ($path -eq '/v0/episodes') {
                    $eps = (1..12 | ForEach-Object { "{`"type`":0,`"sort`":$_,`"name_cn`":`"第 $_ 集`"}" }) -join ','
                    if ($req.QueryString['subject_id'] -eq '1005') {
                        # 只有真实分集响应带特别篇，不能把按总集数生成的占位按钮当作回填完成。
                        $eps += ',{"type":1,"sort":1,"name_cn":"特别篇"}'
                        Send-Json $res "{`"data`":[$eps]}" $slowEpisodes
                    } else {
                        Send-Json $res "{`"data`":[$eps]}"
                    }
                    continue
                }
                if ($path -in '/api/src1', '/api/src2') {
                    # 显式按 UTF-8 解码，避免 Windows PowerShell 按本机代码页读取中文关键词。
                    $keyword = [regex]::Match($req.Url.Query, '[?&]wd=([^&]+)').Groups[1].Value
                    $title = [Uri]::UnescapeDataString($keyword)
                    $fast = $path -eq '/api/src1'
                    $roads = if ($fast) { '极光主线$$$极光备用' } else { '樱花蓝光$$$樱花流畅' }
                    # 同源两条别名共用地址，跨源地址不同；首项同名续作不应进入候选。
                    $preview = "$url/player/preview.html?src=$([IO.Path]::GetFileName($path))"
                    $play = '第01集${0}&ep=1#第02集${0}&ep=2' -f $preview
                    $json = @{ code = 1; list = @(
                        @{ vod_name = "${title}第二季"; vod_play_from = '错配线路'; vod_play_url = $play },
                        @{ vod_name = $title; vod_play_from = $roads; vod_play_url = $play + '$$$' + $play }
                    ) } | ConvertTo-Json -Depth 4 -Compress
                    if (-not $fast -and $title -eq $weakTitle) {
                        Send-Json $res $json $slowSource
                    } else {
                        Send-Json $res $json
                    }
                    continue
                }
                if ($path -eq '/rules/kazumi.json') {
                    $json = "{`"name`":`"Kazumi 社区示例源`",`"baseURL`":`"$url`",`"searchURL`":`"$url/player/preview.html?q=@keyword`"}"
                    Send-Json $res $json; continue
                }
                if ($path -eq '/api/v2/comment/search') {
                    Send-Json $res "{`"comments`":[{`"p`":`"1.0,1,16777215`",`"m`":`"这段空镜太美了`"}]}"; continue
                }
                $res.StatusCode = 404; $res.Close()
            }
        } catch {
            # 主线程关闭监听器时，正在等待下一次请求的 GetContext 会被唤醒。
            if ($http.IsListening) { throw }
        }
    }

    $http = [Net.HttpListener]::new()
    $http.Prefixes.Add("$baseUrl/")
    $mock = [PowerShell]::Create()
    $mockRun = $null
    $oldApi = $env:PRISMSHELF_ANIME_API_BASE
    $oldDm = $env:PRISMSHELF_ANIME_DANMAKU_BASE
    $env:PRISMSHELF_ANIME_API_BASE = $baseUrl
    $env:PRISMSHELF_ANIME_DANMAKU_BASE = $baseUrl

    try {
        $http.Start()
        $null = $mock.AddScript($mockScript.ToString())
        foreach ($arg in @($http, $baseUrl, $assetDir, $fallbackImg, $weakTitle, $slowEpisodes, $slowSource)) {
            $null = $mock.AddArgument($arg)
        }
        $mockRun = $mock.BeginInvoke()
        $settings = Join-Path $profileRoot 'atelier.json'
        @{
            LightTheme = $true
            Anime = @{
                Network = @{ Mode = 'direct' }
                Sources = @(
                    @{ Id = 'src1'; Name = '极光动漫'; Kind = 0; ApiUrl = "$baseUrl/api/src1"; Enabled = $true; LatencyMs = 36 },
                    @{ Id = 'src2'; Name = '樱花影视'; Kind = 0; ApiUrl = "$baseUrl/api/src2"; Enabled = $true; LatencyMs = 58 }
                )
                DanmakuEnabled = $true
            }
        } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settings -Encoding UTF8

        $argsList = @('--atelier', '--dir', $emptyGallery, '--width', '1280', '--height', '800')
        $proc, $win, $hwnd = Start-Atelier $argsList $profileRoot
        try {
            $lineCondition = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'AtelierAnimeSourceLine')
            $posterCondition = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'AtelierAnimePosterCard')
            function Wait-SourceHealth([string]$expected) {
                $null = Wait-For $proc {
                    $status = Find-Id $win 'AnimeSourceText'
                    if ($status -and $status.Current.Name -eq $expected) { $status }
                } "实测源状态：$expected" 10
            }
            function Assert-SourceLines([string[]]$expected) {
                $lines = $win.FindAll($descendants, $lineCondition)
                $names = @($lines | ForEach-Object { $_.Current.Name })
                if ($names.Count -ne $expected.Count -or ($expected | Where-Object { $_ -notin $names })) {
                    throw "线路匹配或去重异常：期望 [$($expected -join '，')]，实际 [$($names -join '，')]"
                }
            }

            Invoke-Id $proc $win 'RailAnimeBtn'
            $null = Wait-For $proc {
                $btn = Find-Id $win 'AtelierAnimeHeroWatch'
                # 推荐页的海报墙在两排放送卡之后，小屏首屏可能只露出宽卡。
                if ($btn -and $win.FindFirst($descendants, $posterCondition)) { $btn }
            } '方案 A 在线番剧首页加载完成'
            Start-Sleep -Milliseconds 1500
            $captured.Add((Save-Shot $hwnd '18-anime-hall-sky.png'))

            # 历史延迟不是本次在线证明。选放送表第五部，避开首页前三部的分集预取。
            Wait-SourceHealth '0/2 源可用 · 2 待测'
            Invoke-Id $proc $win 'AtelierAnimeSchedule'
            $card = Wait-For $proc {
                foreach ($item in $win.FindAll($descendants, $posterCondition)) {
                    if ($item.Current.Name -eq $weakTitle -and -not $item.Current.IsOffscreen) { return $item }
                }
            } "放送表海报《$weakTitle》"
            $click = $card.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $click.Invoke()
            $null = Wait-For $proc {
                $context = Find-Id $win 'AnimePlayerContextText'
                if ($context -and $context.Current.Name -eq "$weakTitle · 第 01 集" -and (Find-Id $win 'AtelierAnimeBack')) { $context }
            } '慢分集返回前切入目标放映室' 4
            $openMs = $clock.ElapsedMilliseconds
            if ($openMs -gt 4000) { throw "海报切入放映室过慢：${openMs}ms" }

            # 两个慢请求均已挂起时只查快源候选。网页模式要等所有源解析完才起播。
            $null = Wait-For $proc {
                if ($slowEpisodes.Task.IsCompleted -and $slowSource.Task.IsCompleted) {
                    Find-Id $win 'AtelierAnimeSourceLine'
                }
            } '慢分集与慢源同时挂起时显示快源候选' 5
            Assert-SourceLines @('极光主线 · WEB')
            $fastMs = $clock.ElapsedMilliseconds
            if ($fastMs -gt 5000) { throw "快源候选过慢：${fastMs}ms，切入耗时 ${openMs}ms" }
            $sourceReply = $slowSource.Task.Result
            $sourceReply.Response.Close($sourceReply.Body, $false)
            Wait-SourceHealth '2/2 源可用'
            Assert-SourceLines @('极光主线 · WEB', '樱花蓝光 · WEB')

            Invoke-Id $proc $win 'AtelierAnimeTabEpisodes'
            $null = Wait-For $proc { Find-Id $win 'AtelierAnimeEpBtn' } '慢分集返回前可查看占位选集' 2
            $episodeReply = $slowEpisodes.Task.Result
            $episodeReply.Response.Close($episodeReply.Body, $false)
            $episodeCondition = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'AtelierAnimeEpBtn')
            $null = Wait-For $proc {
                foreach ($ep in $win.FindAll($descendants, $episodeCondition)) {
                    if ($ep.Current.Name -eq 'SP1') { return $ep }
                }
            } '分集返回后回填特别篇'
            Write-Host "ANIME_WEAK_NETWORK=PASS OPEN_MS=$openMs FAST_LINE_MS=$fastMs"
            Invoke-Id $proc $win 'AtelierAnimeBack'
            Invoke-Id $proc $win 'AtelierAnimeHome'

            # 缓存刷新故障与后续页故障独立恢复；重试任一页都不得丢失另一页。
            function Wait-CatalogCount([string]$expected) {
                $null = Wait-For $proc {
                    $count = Find-Id $win 'CatalogCountText'
                    if ($count -and $count.Current.Name -eq $expected) { $count }
                } "全部番剧计数：$expected" 10
            }
            Invoke-Id $proc $win 'AtelierAnimeCatalog'
            Invoke-Id $proc $win 'AnimeFilter_Style_奇幻'
            Wait-CatalogCount '共 24 部 · 已展 19'
            $pageFile = Get-ChildItem (Join-Path $profileRoot 'anime-cache') -Recurse -Filter '*.json' | Where-Object {
                $_.Directory.Name -eq 'search' -and (Get-Content $_.FullName -Encoding UTF8 -Raw | ConvertFrom-Json).total -eq 24
            } | Select-Object -First 1
            if (-not $pageFile) { throw '未写入模拟筛选页缓存' }
            $pageFile.LastWriteTimeUtc = [DateTime]::UtcNow.AddHours(-2)
            Invoke-Id $proc $win 'AnimeFilter_Style_全部风格'
            Wait-CatalogCount '5 部'
            Invoke-Id $proc $win 'AnimeFilter_Style_奇幻'
            $null = Wait-For $proc { Find-Id $win 'AtelierAnimeRefreshCached' } '过期快照刷新失败后可单独更新'
            Wait-CatalogCount '共 24 部 · 已展 19'
            Invoke-Id $proc $win 'AtelierAnimeLoadMore'
            $null = Wait-For $proc {
                $button = Find-Id $win 'AtelierAnimeLoadMore'
                if ($button -and $button.Current.Name -eq '重试加载下一页') { $button }
            } '翻页失败时可原位重试' 8
            Wait-CatalogCount '共 24 部 · 已展 19'
            Invoke-Id $proc $win 'AtelierAnimeLoadMore'
            Wait-CatalogCount '共 24 部 · 已展 23'
            Invoke-Id $proc $win 'AtelierAnimeRefreshCached'
            Wait-CatalogCount '24 部'
            Write-Host 'ANIME_CATALOG_RECOVERY=PASS'
            Invoke-Id $proc $win 'AtelierAnimeHome'

            # 测试追番按钮与星夜外观
            Invoke-Id $proc $win 'AtelierAnimeHeroFollow'
            Start-Sleep -Milliseconds 300
            Invoke-Id $proc $win 'AtelierThemeToggle'
            Start-Sleep -Milliseconds 900
            $captured.Add((Save-Shot $hwnd '19-anime-hall-starlight.png'))

            # 切回晴空，打开规则源抽屉订阅 Kazumi 规则 JSON
            Invoke-Id $proc $win 'AtelierThemeToggle'
            Start-Sleep -Milliseconds 300
            Invoke-Id $proc $win 'AtelierAnimeSourcePill'
            $network = Wait-For $proc { Find-Id $win 'AtelierAnimeNetwork' } '番剧网络与代理设置'
            $expander = $network.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            $expander.Expand()
            Invoke-Id $proc $win 'NetworkTest'
            $null = Wait-For $proc {
                $hint = Find-Id $win 'NetworkHint'
                if ($hint -and $hint.Current.Name -like '目录服务可达*') { $hint }
            } '本地目录连通性测试'
            Invoke-Id $proc $win 'AtelierAnimeNetworkSave'
            $null = Wait-For $proc {
                $hint = Find-Id $win 'NetworkHint'
                if ($hint -and $hint.Current.Name -like '已保存*') { $hint }
            } '网络配置保存'
            $expander.Collapse()
            $ruleInput = Wait-For $proc { Find-Id $win 'AtelierAnimeRuleInput' } '规则源订阅输入框'
            $ruleInput.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("$baseUrl/rules/kazumi.json")
            Invoke-Id $proc $win 'AtelierAnimeRuleAdd'
            # 旧版 Kazumi 搜索页可订阅，但不能算作通过标题与集号校验的播放源。
            Wait-SourceHealth '2/3 源可用 · 1 待测'
            Invoke-Id $proc $win 'AtelierAnimeDrawerClose'
            Start-Sleep -Milliseconds 300

            # 进入嵌入式在线多源放映室并切源
            Invoke-Id $proc $win 'AtelierAnimeHeroWatch'
            $null = Wait-For $proc { Find-Id $win 'AtelierAnimeSourceLine' } '多源线路列表渲染'
            Start-Sleep -Milliseconds 1800
            Assert-SourceLines @('极光主线 · WEB', '樱花蓝光 · WEB')
            $lines = $win.FindAll($descendants, $lineCondition)
            $lines[1].GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 1200
            $captured.Add((Save-Shot $hwnd '20-anime-player.png'))

            # 放映室内打开规则源抽屉验证可见与关闭后恢复
            Invoke-Id $proc $win 'AtelierAnimeSourcePill'
            $null = Wait-For $proc { Find-Id $win 'AtelierAnimeRuleInput' } '放映室内规则源抽屉可见'
            Start-Sleep -Milliseconds 400
            $captured.Add((Save-Shot $hwnd '21-anime-player-drawer.png'))
            Invoke-Id $proc $win 'AtelierAnimeDrawerClose'
            Start-Sleep -Milliseconds 400

            # 验证放映室顶栏追番按钮切换（先取消再重新追番）
            $playerFollow = Wait-For $proc { Find-Id $win 'AtelierAnimePlayerFollow' } '放映室追番按钮'
            $playerFollow.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 250
            $playerFollow.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 250

            # 星夜暗色模式切换「选集」与「切换资源」双 Tab，并验证 980x680 窄窗
            Invoke-Id $proc $win 'AtelierThemeToggle'
            Start-Sleep -Milliseconds 400
            Invoke-Id $proc $win 'AtelierAnimeTabEpisodes'
            Start-Sleep -Milliseconds 350
            $captured.Add((Save-Shot $hwnd '22-anime-player-episodes-dark.png'))
            Invoke-Id $proc $win 'AtelierAnimeTabSources'
            Start-Sleep -Milliseconds 250
            [void][AtelierVerify.Native]::MoveWindow($hwnd, 80, 60, 980, 680, $true)
            Start-Sleep -Milliseconds 500
            $captured.Add((Save-Shot $hwnd '23-anime-player-narrow.png'))
            Invoke-Id $proc $win 'AtelierThemeToggle'
            Start-Sleep -Milliseconds 250

            # 验证返回、追番页状态筛选、取消追番与撤销恢复
            Invoke-Id $proc $win 'AtelierAnimeBack'
            Start-Sleep -Milliseconds 400
            Invoke-Id $proc $win 'AtelierAnimeFollow'
            $null = Wait-For $proc { Find-Id $win 'AtelierAnimePosterCard' } '追番列表持久化'
            $captured.Add((Save-Shot $hwnd '24-anime-follow-page.png'))

            # 点击状态胶囊切换为「想看」，然后点击左上角心形取消追番，再点击「撤销」恢复
            Invoke-Id $proc $win 'AtelierAnimeFollowStatusChip'
            Start-Sleep -Milliseconds 250
            Invoke-Id $proc $win 'AtelierAnimeCardFollow'
            $undoBtn = Wait-For $proc { Find-Id $win 'AtelierAnimeUndoUnfollow' } '取消追番后显示撤销按钮'
            Start-Sleep -Milliseconds 200
            $captured.Add((Save-Shot $hwnd '25-anime-follow-undo.png'))
            $undoBtn.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $null = Wait-For $proc { Find-Id $win 'AtelierAnimePosterCard' } '撤销后恢复追番卡片'
        } finally { Stop-Atelier $proc }

        $savedJson = Get-Content -LiteralPath $settings -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($savedJson.Anime.Network.Mode -ne 'direct') { throw '番剧直连偏好未恢复或未保存' }
        if ($savedJson.Anime.Sources.Count -lt 3) { throw "Kazumi 规则源未成功持久化，当前 $($savedJson.Anime.Sources.Count)" }
        if ($savedJson.Anime.FollowedSubjects.PSObject.Properties.Count -lt 1) { throw '追番记录未成功持久化' }
        Write-Host 'ANIME=PASS'
    } finally {
        $env:PRISMSHELF_ANIME_API_BASE = $oldApi
        $env:PRISMSHELF_ANIME_DANMAKU_BASE = $oldDm
        $http.Close()
        try {
            if ($mockRun) { $null = $mock.EndInvoke($mockRun) }
        } finally { $mock.Dispose() }
    }
}

if ($NovelOnly) {
    Test-NovelShelf
    Write-Host "ATELIER_RUN=$runRoot"
    $captured | ForEach-Object { Write-Host "SHOT=$_" }
    return
}

if ($BgmOnly) {
    Test-BgmShelf
    Write-Host "ATELIER_RUN=$runRoot"
    $captured | ForEach-Object { Write-Host "SHOT=$_" }
    return
}

if ($AnimeOnly) {
    Test-AnimeHall
    Write-Host "ATELIER_RUN=$runRoot"
    $captured | ForEach-Object { Write-Host "SHOT=$_" }
    return
}

# 1. 全量数据集 1280x800 多路由与双主题验收
$proc, $win, $hwnd = Start-Atelier @('--atelier', '--dir', $Dataset, '--width', '1280', '--height', '800') $profileRoot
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

    Invoke-Id $proc $win 'AtelierDrawerButton'
    $null = Wait-For $proc { Find-Id $win 'AtelierDrawerClose' } '空间抽屉置顶打开'
    Start-Sleep -Milliseconds 300
    Invoke-Id $proc $win 'AtelierDrawerClose'
    $null = Wait-For $proc { -not (Find-Id $win 'AtelierDrawerClose') } '关闭抽屉不残留'
    Start-Sleep -Milliseconds 300

    $searchEl = Wait-For $proc { Find-Id $win 'AtelierSearchBox' } '顶部搜索框'
    $valPat = $searchEl.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $valPat.SetValue('Wall')
    $null = Wait-For $proc { Find-Id $win 'AtelierSearchResults' } '搜索下拉结果'
    Start-Sleep -Milliseconds 1200
    $captured.Add((Save-Shot $hwnd '11-search-dropdown-1280.png'))
    $searchEl.SetFocus()
    $valPat.SetValue('orange_eyes')
    $results = Wait-For $proc { Find-Id $win 'AtelierSearchResults' } '可选搜索结果'
    $itemType = [Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
    $pieceBadge = [Windows.Automation.PropertyCondition]::new($automation::NameProperty, '作品')
    $items = $results.FindAll($descendants, $itemType)
    $pieceIndex = 0
    while ($pieceIndex -lt $items.Count -and -not $items[$pieceIndex].FindFirst($descendants, $pieceBadge)) { $pieceIndex++ }
    if ($pieceIndex -ge $items.Count) { throw '搜索结果未包含可打开的作品。' }
    if ($automation::FocusedElement.Current.ProcessId -ne $proc.Id) { throw '搜索框未获得焦点。' }
    # 搜索默认选中第一项。用方向键定位作品并按 Enter 打开。
    for ($i = 0; $i -lt $pieceIndex; $i++) {
        [Windows.Forms.SendKeys]::SendWait('{DOWN}')
    }
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')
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
$proc, $win, $hwnd = Start-Atelier @('--atelier', '--dir', $Dataset, '--width', '1920', '--height', '1080') $profileRoot
try {
    $null = Wait-For $proc { Find-Id $win 'AtelierHeroOpen' } '1920 Hero'
    Start-Sleep -Milliseconds 1800
    $captured.Add((Save-Shot $hwnd '10-exhibition-1920.png'))
} finally {
    Stop-Atelier $proc
}

# 3. 最小尺寸 960x620 顶栏防挤压与 Hero 全切幕（含长标题）防裁切几何断言
$compactProfile = Join-Path $runRoot 'profile-compact'
$null = New-Item -ItemType Directory -Force -Path $compactProfile
$proc, $win, $hwnd = Start-Atelier @('--atelier', '--dir', $Dataset, '--width', '960', '--height', '620') $compactProfile
try {
    $heroOpen = Wait-For $proc { Find-Id $win 'AtelierHeroOpen' } '960 Hero'
    $themeAll = Wait-For $proc { Find-Id $win 'ThemeCard_all' } '960 主题卡'
    $routeExplore = Wait-For $proc { Find-Id $win 'RouteExplore' } '960 顶栏探索标签'
    $statusBtn = Wait-For $proc { Find-Id $win 'HeaderStatusBtn' } '960 顶栏状态胶囊'
    Start-Sleep -Milliseconds 600
    $rExplore = $routeExplore.Current.BoundingRectangle
    $rStatus = $statusBtn.Current.BoundingRectangle
    if ($rExplore.Right -gt $rStatus.Left) {
        throw "960px 顶栏路由槽与状态胶囊发生挤压重叠：RouteExplore.Right=$($rExplore.Right) > HeaderStatusBtn.Left=$($rStatus.Left)"
    }
    $cutIdx = 0
    while ($true) {
        $cutBtn = Find-Id $win "AtelierHeroCut_$cutIdx"
        if (-not $cutBtn) { break }
        $cutBtn.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 250
        $rOpen = (Find-Id $win 'AtelierHeroOpen').Current.BoundingRectangle
        $rTheme = (Find-Id $win 'ThemeCard_all').Current.BoundingRectangle
        $rCut = $cutBtn.Current.BoundingRectangle
        if ($rOpen.Height -lt 28) { throw "CUT $($cutIdx + 1) 立即鉴赏按钮高度异常：$($rOpen.Height)" }
        if ($rCut.Height -lt 22) { throw "CUT $($cutIdx + 1) 切幕按钮被挤压裁切：Height=$($rCut.Height)" }
        if ($rCut.Top -lt ($rOpen.Bottom + 8)) { throw "CUT $($cutIdx + 1) 切幕按钮覆盖操作钮或参数表：Cut.Top=$($rCut.Top), Open.Bottom=$($rOpen.Bottom)" }
        if ($rCut.Bottom -gt ($rTheme.Top - 20)) { throw "CUT $($cutIdx + 1) 切幕按钮超出 Hero 边界：Cut.Bottom=$($rCut.Bottom), Theme.Top=$($rTheme.Top)" }
        $cutIdx++
    }
    if ($cutIdx -lt 2) { throw "未找到足够的 Hero 切幕按钮进行长标题回归（找到 $cutIdx 个）" }
    # 回到长标题 CUT 02 截图留证。
    Invoke-Id $proc $win 'AtelierHeroCut_1'
    Start-Sleep -Milliseconds 900
    $captured.Add((Save-Shot $hwnd '12-exhibition-compact-960.png'))
    Write-Host "HERO_COMPACT_BOUNDS=PASS (cuts=$cutIdx)"
} finally {
    Stop-Atelier $proc
}

Write-Host "ATELIER_RUN=$runRoot"
$captured | ForEach-Object { Write-Host "SHOT=$_" }
