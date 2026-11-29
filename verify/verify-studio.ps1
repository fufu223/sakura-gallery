#requires -Version 5.1
<#
.SYNOPSIS
在可交互的 Windows 桌面验收发布版私人藏馆，输出本次窗口截图的完整路径。
.DESCRIPTION
无参数启动发布程序。每次在 verify/runs 下建立唯一的临时数据目录，隔离个人记录、
工作台和媒体输入。先验收未配置的用户，再引导测试目录，最后关闭进程并重启验收。
超时、错页、空白截图、存档或回跳不符都会抛错，已生成的证据留在本次目录。
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-studio.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repoRoot 'dist\V003-cel\映集.exe'
if (-not [IO.File]::Exists($exe)) { throw "找不到发布程序 $exe，请先完成发布。" }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
if (-not ('StudioAcceptance.Native' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
namespace StudioAcceptance {
    public static class Native {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [StructLayout(LayoutKind.Sequential)] struct Mouse { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)] struct Data { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public Keyboard Keyboard; }
        [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public Data Data; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
        public static void Press(ushort key) {
            // 发送真实按下/释放，避免 SendKeys 将字母按语言环境解释为输入法文本。
            var down = new Input { Type = 1 };
            down.Data.Keyboard.Key = key;
            down.Data.Keyboard.Flags = key == 0x27 ? 1u : 0u;
            var up = down;
            up.Data.Keyboard.Flags |= 2;
            if (SendInput(2, new Input[] { down, up }, Marshal.SizeOf(typeof(Input))) != 2)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
        [StructLayout(LayoutKind.Sequential)]
        public struct Point { public int X, Y; }
    }
}
'@
}
[void][StudioAcceptance.Native]::SetProcessDPIAware()
$originalPointer = [StudioAcceptance.Native+Point]::new()
$restorePointer = [StudioAcceptance.Native]::GetCursorPos([ref]$originalPointer)
$runId = [guid]::NewGuid().ToString('N')
$runRoot = Join-Path $PSScriptRoot "runs\studio-$runId"
$profileRoot = Join-Path $runRoot 'profile'
$workbenchRoot = Join-Path $runRoot 'workbench'
$shots = [Collections.Generic.List[string]]::new()
$automation = [Windows.Automation.AutomationElement]
$descendants = [Windows.Automation.TreeScope]::Descendants
$appProcess = $null
$window = $null
$windowHandle = [IntPtr]::Zero
$phase = '初始化'

function Wait-For([scriptblock]$Probe, [string]$Description, [int]$Seconds = 15) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($appProcess -and $appProcess.HasExited) { throw "应用提前退出，退出码 $($appProcess.ExitCode)" }
        try {
            $result = & $Probe
            if ($result) { return $result }
        } catch [Windows.Automation.ElementNotAvailableException] {
            # 导航或异步刷新可以替换自动化节点，下次从窗口重新查找。
        }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt $Seconds)
    throw "等待超时（${Seconds}s）· $phase · $Description"
}

function Find-Id([string]$Id, [switch]$IncludeOffscreen) {
    $condition = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, $Id)
    $element = $window.FindFirst($descendants, $condition)
    if ($element -and ($IncludeOffscreen -or -not $element.Current.IsOffscreen)) { return $element }
}

function Wait-Id([string]$Id) { Wait-For { Find-Id $Id } "显示控件 $Id" }

function Invoke-Id([string]$Id) {
    $element = Wait-For {
        $button = Find-Id $Id
        if ($button -and $button.Current.IsEnabled) { $button }
    } "可操作控件 $Id"
    $element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Get-TextValue([string]$Id) {
    $element = Wait-Id $Id
    $element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
}

function Wait-Name([string]$Id, [string]$Expected) {
    $null = Wait-For {
        $element = Find-Id $Id
        $element -and $element.Current.Name -eq $Expected
    } "$Id 显示「$Expected」"
}

function Get-Foreground {
    if ([StudioAcceptance.Native]::GetForegroundWindow() -ne $windowHandle) {
        [void][StudioAcceptance.Native]::SetForegroundWindow($windowHandle)
    }
    $null = Wait-For { [StudioAcceptance.Native]::GetForegroundWindow() -eq $windowHandle } '验收窗口获得前台输入焦点' 3
}

function Send-StudioKey([string]$Key) {
    Get-Foreground
    $virtualKeys = @{ 's' = 0x53; 'i' = 0x49; '{ESC}' = 0x1B; '{RIGHT}' = 0x27 }
    if (-not $virtualKeys.ContainsKey($Key)) { throw "不支持的按键 $Key" }
    [StudioAcceptance.Native]::Press($virtualKeys[$Key])
}

function Move-ToControl([string]$Id, [double]$Fraction = 0.5) {
    Get-Foreground
    $rect = (Wait-Id $Id).Current.BoundingRectangle
    if ($rect.IsEmpty -or $rect.Width -lt 1 -or $rect.Height -lt 1) { throw "控件无可指向区域 $Id" }
    if (-not [StudioAcceptance.Native]::SetCursorPos([int]($rect.Left + $rect.Width * $Fraction), [int]($rect.Top + $rect.Height / 2))) {
        throw "无法指向控件 $Id"
    }
}

function Start-Studio {
    $info = [Diagnostics.ProcessStartInfo]::new($exe)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = Split-Path -Parent $exe
    $info.EnvironmentVariables['PRISMSHELF_DATA'] = $profileRoot
    $info.EnvironmentVariables['DSH_HOME'] = $workbenchRoot
    $info.EnvironmentVariables['PRISMSHELF_SOFTWARE_RENDER'] = '1'
    $info.EnvironmentVariables.Remove('PRISMSHELF_CLASSIC')
    $script:appProcess = [Diagnostics.Process]::Start($info)
    $byPid = [Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $appProcess.Id)
    $byId = [Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'StudioWindow')
    $byTitle = [Windows.Automation.PropertyCondition]::new($automation::NameProperty, '映集 · 私人藏馆')
    $match = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($byPid, $byId, $byTitle))
    $script:window = Wait-For {
        $candidate = $automation::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $match)
        if ($candidate -and $candidate.Current.NativeWindowHandle) { $candidate }
    } '本次进程的私人藏馆主窗口' 30
    $script:windowHandle = [IntPtr]$window.Current.NativeWindowHandle
    $null = Wait-Id 'HomePrimary'
}

function Stop-Studio {
    if (-not $appProcess) { return }
    try {
        if (-not $appProcess.HasExited) {
            if (-not $appProcess.CloseMainWindow() -or -not $appProcess.WaitForExit(7000)) {
                # 超时只回收脚本自己启动的进程。强制退出不能算作正常的重启验收。
                if (-not $appProcess.HasExited) { $appProcess.Kill(); $appProcess.WaitForExit() }
                throw '验收进程未能正常关闭'
            }
        }
        if ($appProcess.ExitCode -ne 0) { throw "应用退出码 $($appProcess.ExitCode)" }
    } finally {
        $appProcess.Dispose()
        $script:appProcess = $null
        $script:window = $null
        $script:windowHandle = [IntPtr]::Zero
    }
}

function Assert-Picture([Drawing.Bitmap]$Picture, [string]$Label) {
    if ($Picture.Width -lt 160 -or $Picture.Height -lt 90) { throw "图像尺寸异常 $Label" }
    # 采样内区，避开窗口外框。PrintWindow 即使成功，也可能只返回黑色或单色位图。
    $colors = [Collections.Generic.HashSet[int]]::new()
    for ($y = 2; $y -lt 46; $y++) {
        for ($x = 2; $x -lt 78; $x++) {
            $pixel = $Picture.GetPixel([int]($Picture.Width * $x / 80), [int]($Picture.Height * $y / 48))
            [void]$colors.Add($pixel.ToArgb())
            if ($colors.Count -ge 12) { return }
        }
    }
    throw "图像内区缺少可见内容 $Label，采样只发现 $($colors.Count) 种颜色。"
}

function Save-WindowShot([string]$Name) {
    Start-Sleep -Milliseconds 200 # 让 UIA 已就绪的页面完成实际合成。
    $bounds = [StudioAcceptance.Native+Rect]::new()
    if (-not [StudioAcceptance.Native]::GetWindowRect($windowHandle, [ref]$bounds)) { throw '无法读取窗口范围' }
    # GDI 的设备上下文不保证填充 Alpha；RGB 位图确保 PNG 在查看器中也呈现实际屏幕色。
    $bitmap = [Drawing.Bitmap]::new(($bounds.Right - $bounds.Left), ($bounds.Bottom - $bounds.Top), [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc = $graphics.GetHdc()
            try {
                if (-not [StudioAcceptance.Native]::PrintWindow($windowHandle, $dc, 2)) { throw "窗口截图失败 $Name" }
            } finally { $graphics.ReleaseHdc($dc) }
        } finally { $graphics.Dispose() }
        Assert-Picture $bitmap $Name
        $destination = Join-Path $runRoot "$Name.png"
        $bitmap.Save($destination, [Drawing.Imaging.ImageFormat]::Png)
        $shots.Add($destination)
    } finally { $bitmap.Dispose() }
}

function Test-DisplayedStill([string]$Screenshot, [string]$File) {
    $outer = $window.Current.BoundingRectangle
    $image = (Wait-Id 'Scene.Image').Current.BoundingRectangle
    $screen = [Drawing.Bitmap]::new($Screenshot)
    try {
        $frame = [Drawing.Bitmap]::new($File)
        try {
            # 用大图节点在窗口中的相对位置取样，允许 DPI、相邻像素和缩略解码造成的色差。
            $difference = 0.0
            $count = 0
            for ($y = 2; $y -le 10; $y++) {
                for ($x = 2; $x -le 18; $x++) {
                    $u = $x / 20.0
                    $v = $y / 12.0
                    $px = [int](($image.Left - $outer.Left + $image.Width * $u) * $screen.Width / $outer.Width)
                    $py = [int](($image.Top - $outer.Top + $image.Height * $v) * $screen.Height / $outer.Height)
                    $actual = $screen.GetPixel($px, $py)
                    $expected = $frame.GetPixel([int]($frame.Width * $u), [int]($frame.Height * $v))
                    $difference += [Math]::Abs($actual.R - $expected.R) + [Math]::Abs($actual.G - $expected.G) + [Math]::Abs($actual.B - $expected.B)
                    $count += 3
                }
            }
            $meanError = $difference / $count
            if ($meanError -gt 30) { throw ('大图截图与保存的 PNG 不符，平均通道色差 {0:F1}/255' -f $meanError) }
        } finally { $frame.Dispose() }
    } finally { $screen.Dispose() }
}

function Test-PathsTab([string]$Tab, [string[]]$Keys, $Expected) {
    $tabItem = Wait-Id $Tab
    $tabItem.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    foreach ($key in $Keys) {
        $value = if ($Expected) { $Expected[$key] } else { '未选择' }
        $row = Wait-For { Find-Id "PathsSelect$key" -IncludeOffscreen } "$key 路径选择行"
        $selection = $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
        $selection.Select()
        $null = Wait-For { $selection.Current.IsSelected -and (Find-Id "PathsValue$key").Current.Name -eq $value } "$key 选中后详情显示「$value」"
    }
}

function Get-Position {
    $text = (Wait-Id 'TheaterPosition').Current.Name
    if ($text -notmatch '^(\d+):([0-5]\d)(?:\.(\d+))?$') { throw "无法识别播放器时间「$text」" }
    return (60 * [double]$Matches[1] + [double]$Matches[2] + [double]("0." + $Matches[3]))
}

function Show-SavedStill([string]$File) {
    Invoke-Id 'NavGallery'
    $null = Wait-Id 'Scene.Wall'
    Invoke-Id ("Scene.Tile." + $File)
    $null = Wait-For {
        (Find-Id 'Scene.Viewer') -and (Find-Id 'Scene.Image') -and -not (Find-Id 'Scene.ImageError')
    } '刚保存的 PNG 在大图页解码完成'
}

function Test-GalleryOrganize {
    Invoke-Id 'Scene.Filter.Pages'
    $null = Wait-For { (Find-Id 'Scene.Filter.Pages').Current.ItemStatus -eq '当前来源' -and -not (Find-Id 'Scene.Tile.sample:1') } '小说彩页过滤内置分镜'
    Invoke-Id 'Scene.Filter.Stills'
    $a = 'Scene.Tile.sample:1'
    $b = 'Scene.Tile.sample:2'
    $null = Wait-Id $a
    $null = Wait-Id $b
    Invoke-Id 'Scene.SelectMode'
    Invoke-Id $a
    Wait-Name 'Scene.SelectionCount' '已选 1 张'
    (Get-TextValue 'Scene.TagInput').SetValue('保留标签')
    Invoke-Id 'Scene.ApplyTags'
    $null = Wait-For { (Find-Id $a).Current.HelpText -like '*保留标签*' } '单选写入已有标签'
    Invoke-Id $b
    Wait-Name 'Scene.SelectionCount' '已选 2 张'
    (Get-TextValue 'Scene.TagInput').SetValue('保留标签，新标签')
    Invoke-Id 'Scene.ApplyTags'
    $null = Wait-For { (Find-Id $a).Current.HelpText -like '*新标签*' -and (Find-Id $b).Current.HelpText -like '*新标签*' } '两个选中画片均有新标签'
    Save-WindowShot '07b-batch-tags'
    Invoke-Id 'Scene.UndoTags'
    $null = Wait-For {
        $first = (Find-Id $a).Current.HelpText
        $second = (Find-Id $b).Current.HelpText
        $first -like '*保留标签*' -and $first -notlike '*新标签*' -and $second -notmatch '保留标签|新标签'
    } '批量撤销仅删除这次实际新增的标签'
    Invoke-Id 'Scene.SelectMode'
    Invoke-Id 'Scene.Filter.All'
}

function New-MediaFixtures {
    # 两帧 4×4 的无压缩 DIB AVI。给关联候选提供合法的小文件，无需安装视频编码器。
    $clip = [Convert]::FromBase64String('UklGRnABAABBVkkgTElTVMAAAABoZHJsYXZpaDgAAABAQg8AMAAAAAAAAAAQAAAAAgAAAAAAAAABAAAAMAAAAAQAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAExJU1R0AAAAc3RybHN0cmg4AAAAdmlkc0RJQiAAAAAAAAAAAAAAAAABAAAAAQAAAAAAAAACAAAAMAAAAP////8AAAAAAAAAAAQABABzdHJmKAAAACgAAAAEAAAABAAAAAEAGAAAAAAAMAAAAAAAAAAAAAAAAAAAAAAAAABMSVNUdAAAAG1vdmkwMGRiMAAAAElxmklxmklxmklxmklxmklxmklxmklxmklxmklxmklxmklxmklxmklxmklxmklxmjAwZGIwAAAASXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaSXGaaWR4MSAAAAAwMGRiEAAAAAQAAAAwAAAAMDBkYhAAAAA8AAAAMAAAAA==')
    foreach ($year in 1998, 2024) { [IO.File]::WriteAllBytes((Join-Path $paths.Anime "验收雨声 $year.avi"), $clip) }
    $album = Join-Path $paths.Music '配乐实验室'
    [void][IO.Directory]::CreateDirectory($album)
    $wave = Join-Path $album '验收雨声.wav'
    $sampleCount = 8000 * 30
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($wave))
    try {
        $ascii = [Text.Encoding]::ASCII
        $writer.Write($ascii.GetBytes('RIFF')); $writer.Write([int](36 + $sampleCount)); $writer.Write($ascii.GetBytes('WAVEfmt '))
        $writer.Write([int]16); $writer.Write([int16]1); $writer.Write([int16]1)
        $writer.Write([int]8000); $writer.Write([int]8000); $writer.Write([int16]1); $writer.Write([int16]8)
        $writer.Write($ascii.GetBytes('data')); $writer.Write([int]$sampleCount)
        $quiet = [byte[]]::new($sampleCount)
        for ($i = 0; $i -lt $quiet.Length; $i++) { $quiet[$i] = 128 }
        $writer.Write($quiet)
    } finally { $writer.Dispose() }
    [IO.File]::WriteAllText([IO.Path]::ChangeExtension($wave, '.lrc'), "[00:00.00]第一句验收歌词`r`n[00:03.00]第二句验收歌词", [Text.UTF8Encoding]::new($false))
}

function Test-SeriesVersions {
    Invoke-Id 'NavTheater'
    Invoke-Id 'OpenSeries'
    $null = Wait-Id 'SeriesSources'
    $listItem = [Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
    $version = Wait-For {
        $list = Find-Id 'SeriesTargets'
        if ($list) { $list.FindAll($descendants, $listItem) | Where-Object { $_.Current.Name -like '*2024*' } | Select-Object -First 1 }
    } '本地音轨列出真实的 2024 番剧版本'
    $version.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Wait-Name 'SeriesConfirm' '关联到 2024 版'
    Invoke-Id 'SeriesConfirm'
    $null = Wait-For { (Find-Id 'SeriesBinding').Current.Name -like '已绑定*2024*' } '确认第二个版本'
    Save-WindowShot '15-series-linked'
    Invoke-Id 'SeriesUndo'
    Wait-Name 'SeriesBinding' '尚未绑定番剧'
}

function Test-MusicSession {
    Invoke-Id 'NavReader'
    Wait-Name 'ReaderChapterTitle' '雨落在铁皮上'
    Invoke-Id 'NavMusic'
    Wait-Name 'MusicTrackTitle' '验收雨声'
    Wait-Name 'MusicAlbum1' '配乐实验室'
    Invoke-Id 'MusicPlay'
    Wait-Name 'MusicPlay' '暂停'
    $lyrics = Wait-Id 'MusicLyricList'
    $hasSelection = [Windows.Automation.SelectionPattern]::Pattern
    $null = Wait-For {
        $selected = @($lyrics.GetCurrentPattern($hasSelection).Current.GetSelection())
        $selected.Count -eq 1 -and $selected[0].Current.Name -like '*第二句验收歌词*'
    } 'PCM 播放到第二条 LRC 时间戳'
    $firstCue = $lyrics.FindFirst($descendants, [Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem))
    $firstCue.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $range = (Wait-Id 'MusicTimeline').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
    $null = Wait-For { $range.Current.Value -lt 2 } '选择第一条歌词将音轨定位到片头'
    Invoke-Id 'MusicBindChapter'
    Wait-Name 'MusicBindChapter' '解除本章绑定'
    Save-WindowShot '14-music-lyrics'
    Invoke-Id 'NavReader'
    $null = Wait-Id 'MiniPause'
    Invoke-Id 'MiniPause'
    $null = Wait-For { -not (Find-Id 'MiniPause') } '跨页暂停当前音轨'
    Invoke-Id 'NavMusic'
    Wait-Name 'MusicPlay' '播放'
}

function Show-GalleryTools {
    if (-not (Find-Id 'Scene.Favorite')) { Send-StudioKey 'i' }
    $null = Wait-Id 'Scene.Note'
}

$readKeys = @('Anime', 'Novel', 'Gallery', 'Music', 'Index')
$storageKeys = @('Stills', 'Pages', 'Records')
$paths = [ordered]@{}
$note = "验收手记 $runId"
try {
    [void][IO.Directory]::CreateDirectory($profileRoot)
    [void][IO.Directory]::CreateDirectory($workbenchRoot)
    $phase = '裸用户首次启动'
    Start-Studio
    Wait-Name 'HomeTime' '00:00 / 00:18'
    Wait-Name 'HomeFrameCaption' '分镜 1 · 00:00'
    Save-WindowShot '01-home'
    Invoke-Id 'NavPaths'
    Test-PathsTab 'PathsReadTab' $readKeys $null
    Save-WindowShot '02-empty-sources'
    Test-PathsTab 'PathsStorageTab' $storageKeys $null
    Save-WindowShot '03-empty-storage'
    Invoke-Id 'NavHome'
    Invoke-Id 'HomePrimary'
    Wait-Name 'TheaterDuration' '00:18.0'
    $beforeCapture = @([IO.Directory]::GetFiles($runRoot, '*.png', [IO.SearchOption]::AllDirectories))
    Send-StudioKey 's'
    $null = Wait-For { (Find-Id 'StudioNotice').Current.Name -like '*暂存*留影保存位置*' } '未设输出时暂存本帧并引导选择位置'
    Wait-Name 'TheaterPlayPause' '播放'
    $afterCapture = @([IO.Directory]::GetFiles($runRoot, '*.png', [IO.SearchOption]::AllDirectories))
    if (Compare-Object $beforeCapture $afterCapture) { throw '尚未选择输出目录，留影操作改变了 PNG 文件清单' }
    Save-WindowShot '03a-pending-still'
    Invoke-Id 'NoticeAction'
    Wait-Name 'PathsDetailTitle' '保存这一帧'
    Wait-Name 'PathsCaptureTitle' '雨停之前'
    $stamp = (Wait-Id 'PathsCaptureStamp').Current.Name
    if ($stamp -notmatch '^\d{2}:\d{2}$') { throw "待保存画片缺少有效时间 $stamp" }
    Wait-Name 'PathsCaptureImage' "雨停之前 $stamp"
    if (-not (Wait-Id 'PathsSelectStills').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { throw '保存画片时没有自动选中留影目录' }
    Save-WindowShot '03b-pending-destination'
    Test-PathsTab 'PathsStorageTab' $storageKeys $null
    Invoke-Id 'PathsCancel'
    $null = Wait-For { (Find-Id 'StudioNotice').Current.Name -like '*这一帧*本次会话*' } '取消选址后保存入口与原帧仍在'
    Send-StudioKey '{ESC}'
    $null = Wait-Id 'HomePrimary'
    Stop-Studio
    Write-Host '通过 · 首次启动八项路径均未选择，留影键暂存原帧，取消后可返回首页'

    $phase = '引导隔离路径'
    # 引导文件只在进程关闭后写入。所有源和输出是本次运行下互不嵌套的兄弟目录。
    foreach ($key in ($readKeys + $storageKeys)) {
        $dir = Join-Path $runRoot $key
        [void][IO.Directory]::CreateDirectory($dir)
        if ($key -eq 'Index') {
            $paths[$key] = Join-Path $dir 'index.json'
            [IO.File]::WriteAllText($paths[$key], '{"entries":[]}', [Text.UTF8Encoding]::new($false))
        } else { $paths[$key] = $dir }
    }
    $bootstrap = Join-Path $profileRoot 'studio-paths.json'
    [IO.File]::WriteAllText($bootstrap, ($paths | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    Start-Studio
    Invoke-Id 'NavPaths'
    Test-PathsTab 'PathsReadTab' $readKeys $paths
    Test-PathsTab 'PathsStorageTab' $storageKeys $paths
    if ((Wait-Id 'PathsApply').Current.IsEnabled) { throw '仅切换路径条目就产生了未应用的更改' }
    Invoke-Id 'PathsClearRecords'
    Wait-Name 'PathsValueRecords' '未选择'
    if (-not (Wait-Id 'PathsApply').Current.IsEnabled) { throw '清除记录目录后没有可应用的草稿' }
    Test-PathsTab 'PathsReadTab' @('Index') $paths
    Test-PathsTab 'PathsStorageTab' @('Records') $null
    Invoke-Id 'PathsCancel'
    $null = Wait-Id 'HomePrimary'
    Invoke-Id 'NavPaths'
    Test-PathsTab 'PathsStorageTab' @('Records') $paths
    Invoke-Id 'NavHome'

    $phase = '独立页面导航'
    Invoke-Id 'NavTheater'
    $null = Wait-Id 'AnimeLibrary'
    Save-WindowShot '04-anime-library'
    Invoke-Id 'AnimePoster0'
    Invoke-Id 'AnimeEpisode1'
    Save-WindowShot '04b-episode-selection'
    Invoke-Id 'AnimePlay'
    Wait-Name 'TheaterDuration' '00:18.0'
    $chapterStart = Get-Position
    if ($chapterStart -lt 5.9 -or $chapterStart -ge 12) { throw "选择分镜二后从 $chapterStart 秒开始放映" }
    Invoke-Id 'TheaterSubtitles'
    $null = Wait-Id 'TheaterChooseSubtitle'
    if ((Wait-Id 'TheaterAudioTracks').Current.IsEnabled) { throw '无声样片提供了可切换的音轨' }
    Invoke-Id 'TheaterDrawerClose'
    if ((Wait-Id 'TheaterVolume').Current.IsEnabled -or (Wait-Id 'TheaterMute').Current.IsEnabled) { throw '无声样片的音量操作应禁用' }
    Invoke-Id 'NavReader'
    Wait-Name 'ReaderChapterTitle' '雨落在铁皮上'
    Save-WindowShot '05-reader'
    Invoke-Id 'ReaderCard2'
    Wait-Name 'ReaderChapterTitle' '雨落在铁皮上'
    Invoke-Id 'ReaderCard2'
    Wait-Name 'ReaderChapterTitle' '寄往明天的信'
    Invoke-Id 'ReaderPreviousChapter'
    Wait-Name 'ReaderChapterTitle' '雨落在铁皮上'
    Invoke-Id 'NavMusic'
    $null = Wait-For { (Find-Id 'MusicEmpty').Current.Name -like '*没有可播放的本地音频*' } '原声空库提示'
    Save-WindowShot '06-music'
    Invoke-Id 'NavGallery'
    $null = Wait-Id 'Scene.Wall'
    Save-WindowShot '07-gallery'
    Test-GalleryOrganize
    Invoke-Id 'SearchButton'
    (Get-TextValue 'SearchBox').SetValue($runId)
    $null = Wait-For { (Find-Id 'SearchBox').Current.HelpText -eq '没有匹配的作品' } '唯一随机词无搜索结果'
    (Get-TextValue 'SearchBox').SetValue('雨停之前')
    $null = Wait-For {
        $list = Find-Id 'SearchResults'
        if ($list) {
            $type = [Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
            $list.FindFirst($descendants, $type)
        }
    } '搜索内置样片返回作品'
    Save-WindowShot '08-search'
    Send-StudioKey '{ESC}'
    $null = Wait-For { -not (Find-Id 'SearchBox') -and (Find-Id 'Scene.Wall') } '退出搜索返回画集'
    Write-Host '通过 · 番剧、文库、原声、画集与全局搜索'

    $phase = '放映与留影'
    Invoke-Id 'NavHome'
    Invoke-Id 'HomePrimary'
    Wait-Name 'TheaterDuration' '00:18.0'
    Wait-Name 'TheaterPlayPause' '暂停'
    Invoke-Id 'TheaterPlayPause'
    Wait-Name 'TheaterPlayPause' '播放'
    $beforeSeek = Get-Position
    Send-StudioKey '{RIGHT}'
    $null = Wait-For { (Get-Position) -ge ($beforeSeek + 4.8) } '向右跳到非零时刻'
    $capturedAt = Get-Position
    Save-WindowShot '09-theater-paused'
    Move-ToControl 'TheaterTimeline' 0.65
    $null = Wait-Id 'TheaterPreviewTime'
    Save-WindowShot '10-timeline-preview'
    if ([Math]::Abs((Get-Position) - $capturedAt) -gt 0.11) { throw '时间轴预览改变了暂停位置' }
    Move-ToControl 'NavHome'
    Invoke-Id 'TheaterCapture'
    $null = Wait-For { (Find-Id 'StudioNotice').Current.Name -like '*已收入画集*' } '留影写入成功的反馈'
    $stills = @([IO.Directory]::GetFiles($paths.Stills, '*.png', [IO.SearchOption]::AllDirectories))
    if ($stills.Count -ne 1) { throw "留影目录应有一张 PNG，实际 $($stills.Count) 张" }
    $stillFile = $stills[0]
    $frame = [Drawing.Bitmap]::new($stillFile)
    try {
        if ($frame.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid) { throw '保存的留影不是 PNG' }
        Assert-Picture $frame '样片留影'
    } finally { $frame.Dispose() }
    $marker = Wait-For {
        $type = [Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
        $window.FindAll($descendants, $type) | Where-Object { $_.Current.AutomationId -match '^TheaterMark_\d+$' } | Select-Object -First 1
    } '时间轴创建留影标记'
    $markerSeconds = [long]($marker.Current.AutomationId -replace '^TheaterMark_', '') / 1000.0
    if ([Math]::Abs($markerSeconds - $capturedAt) -gt 0.11) { throw "标记位置 $markerSeconds 与留影位置 $capturedAt 不符" }
    Invoke-Id 'NavHome'
    $null = Wait-Id 'HomePrimary'

    $phase = '画集鉴赏与回跳'
    Show-SavedStill $stillFile
    Save-WindowShot '11-saved-still'
    Test-DisplayedStill $shots[$shots.Count - 1] $stillFile
    Show-GalleryTools
    Invoke-Id 'Scene.Favorite'
    $null = Wait-For { (Find-Id 'Scene.Favorite').Current.ItemStatus -eq '已收藏' } '收藏刚保存的留影'
    Invoke-Id 'Scene.Note'
    (Get-TextValue 'Scene.NoteText').SetValue($note)
    Invoke-Id 'Scene.NoteSave'
    $null = Wait-For { -not (Find-Id 'Scene.NoteText') } '保存手记后返回大图'
    Show-GalleryTools
    Invoke-Id 'Scene.Source'
    Wait-Name 'TheaterPlayPause' '播放'
    $null = Wait-For { [Math]::Abs((Get-Position) - $markerSeconds) -le 0.11 } "回跳至标记时刻 $markerSeconds 秒并暂停"
    Save-WindowShot '12-back-to-source'
    Stop-Studio
    Write-Host "通过 · PNG 留影已解码，画集回到 $markerSeconds 秒的原帧"

    $phase = '重启恢复个人记录'
    $recordsFile = Join-Path $paths.Records 'studio-records.json'
    $records = [IO.File]::ReadAllText($recordsFile) | ConvertFrom-Json
    if ($records.Favorites -notcontains $stillFile -or $records.Notes.("image:" + $stillFile) -ne $note) {
        throw '指定个人记录目录中缺少本次留影的收藏或手记'
    }
    Start-Studio
    Show-SavedStill $stillFile
    Show-GalleryTools
    $null = Wait-For { (Find-Id 'Scene.Favorite').Current.ItemStatus -eq '已收藏' } '新进程恢复收藏'
    Invoke-Id 'Scene.Note'
    if ((Get-TextValue 'Scene.NoteText').Current.Value -ne $note) { throw '新进程未读回刚保存的手记' }
    Save-WindowShot '13-restored-note'
    Invoke-Id 'Scene.NoteCancel'
    Show-GalleryTools
    Invoke-Id 'Scene.Source'
    Wait-Name 'TheaterPlayPause' '播放'
    $null = Wait-For { [Math]::Abs((Get-Position) - $markerSeconds) -le 0.11 } '新进程恢复留影来源和精确位置'
    Stop-Studio
    Write-Host '通过 · 新进程恢复收藏、手记和留影来源'

    $phase = '真实原声与版本关联'
    New-MediaFixtures
    $sources = @([IO.Directory]::GetFiles($paths.Anime)) + @([IO.Directory]::GetFiles($paths.Music, '*', [IO.SearchOption]::AllDirectories))
    $originalHash = @($sources | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })
    Start-Studio
    Test-MusicSession
    Test-SeriesVersions
    Stop-Studio
    for ($i = 0; $i -lt $sources.Count; $i++) {
        if ((Get-FileHash -LiteralPath $sources[$i]).Hash -ne $originalHash[$i]) { throw "源媒体在浏览中发生改变 $($sources[$i])" }
    }
    Write-Host '通过 · 本地 PCM/WAV、分时歌词、跨页暂停、版本关联及撤销，源文件哈希一致'
} catch {
    Write-Warning "失败阶段「$phase」，已生成的证据保留在 $runRoot"
    if ($window -and $appProcess -and -not $appProcess.HasExited) {
        try {
            $focused = $automation::FocusedElement.Current
            Write-Warning ("Focus={0}/{1}; PID={2}; Target={3}" -f $focused.AutomationId, $focused.Name, $focused.ProcessId, $appProcess.Id)
            foreach ($id in 'StudioNotice','TheaterError','TheaterPosition','TheaterPlayPause') {
                $control = Find-Id $id -IncludeOffscreen
                if ($control) { Write-Warning ("{0}={1} (offscreen={2})" -f $id, $control.Current.Name, $control.Current.IsOffscreen) }
            }
            Save-WindowShot 'failure'
        } catch { Write-Warning $_.Exception.Message }
    }
    throw
} finally {
    if ($appProcess) {
        try { Stop-Studio } catch { Write-Warning $_.Exception.Message }
    }
    if ($restorePointer) { [void][StudioAcceptance.Native]::SetCursorPos($originalPointer.X, $originalPointer.Y) }
}
Write-Host "验收通过，共 $($shots.Count) 张窗口截图，保存在 $runRoot"
$shots.ToArray()
