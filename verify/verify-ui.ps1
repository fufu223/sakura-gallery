$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ShelfCapture {
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr hdc, uint flag);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w, out Box rect);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
 [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Pos p);
 [StructLayout(LayoutKind.Sequential)] public struct Pos {public int x,y;}
 [StructLayout(LayoutKind.Sequential)] public struct Box {public int left,top,right,bottom;}
}
'@
[void][ShelfCapture]::SetProcessDPIAware()
$repo=Split-Path -Parent $PSScriptRoot
$app=Join-Path $repo 'dist\atelier\映集.exe'
$testDir=Join-Path $PSScriptRoot ('runs\run-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$env:PRISMSHELF_DATA=$testDir
[void][IO.Directory]::CreateDirectory($testDir)
$auto=[System.Windows.Automation.AutomationElement]
$sub=[System.Windows.Automation.TreeScope]::Descendants
function FindControl($root,$field,$value){$property=if($field -eq 'id'){$auto::AutomationIdProperty}else{$auto::NameProperty}; return $root.FindFirst($sub,[System.Windows.Automation.PropertyCondition]::new($property,$value))}
function ById($root,$id){ FindControl $root 'id' $id }
function Until([scriptblock]$action,[string]$message){$end=[datetime]::Now.AddSeconds(12);do{$result=&$action;if($result){return $result};Start-Sleep -Milliseconds 130}while([datetime]::Now -lt $end);$status=if($main){(ById $main 'Status').Current.Name};$viewCount=if($main){ReadCount $main};throw "Timeout: $message. Window=$($main.Current.Name); Status=$status; Count=$viewCount"}
function Click($element){if(!$element){throw 'Missing button'};$element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Text($element,$value){$element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function ReadCount($w){(ById $w 'CountLabel').Current.Name}
function Capture($target,$filename) {
    $r = New-Object ShelfCapture+Box
    $deadline = [datetime]::UtcNow.AddSeconds(3)
    do {
        $h = if ($target -is [Diagnostics.Process]) {
            $target.Refresh()
            $target.MainWindowHandle
        } else { $target.MainWindowHandle }
        $ready = $h -ne [IntPtr]::Zero -and [ShelfCapture]::GetWindowRect($h,[ref]$r) -and $r.right -gt $r.left -and $r.bottom -gt $r.top
        if (-not $ready) { Start-Sleep -Milliseconds 100 }
    } while (-not $ready -and [datetime]::UtcNow -lt $deadline)
    if (-not $ready) { throw "无法读取截图窗口尺寸：$filename" }
    $bmp=[Drawing.Bitmap]::new($r.right-$r.left,$r.bottom-$r.top)
    try {
        $g=[Drawing.Graphics]::FromImage($bmp)
        try {
            $dc=$g.GetHdc()
            try { if (-not [ShelfCapture]::PrintWindow($h,$dc,2)) { throw "窗口截图失败：$filename" } }
            finally { $g.ReleaseHdc($dc) }
        } finally { $g.Dispose() }
        $bmp.Save((Join-Path $testDir $filename))
    } finally { $bmp.Dispose() }
}
function CaptureMenu($option){
 if(!$option){return}
 $rect=$option.Current.BoundingRectangle
 if($rect.IsEmpty -or $rect.Width -le 0){return}
 $pos=New-Object ShelfCapture+Pos;$pos.x=[int]($rect.X+5);$pos.y=[int]($rect.Y+5)
 $popup=[ShelfCapture]::WindowFromPoint($pos);if($popup -eq [IntPtr]::Zero){return};$proxy=[pscustomobject]@{MainWindowHandle=$popup};$proxy|Add-Member -MemberType ScriptMethod -Name Refresh -Value {};Capture $proxy 'filter-popup.png'
}
function WaitMenuItem([string]$name){
 $end=[datetime]::Now.AddSeconds(12)
 do{
  $byProcess=[System.Windows.Automation.PropertyCondition]::new($auto::ProcessIdProperty,$process.Id)
  $byName=[System.Windows.Automation.PropertyCondition]::new($auto::NameProperty,$name)
  $found=$auto::RootElement.FindFirst($sub,[System.Windows.Automation.AndCondition]::new(@($byProcess,$byName)))
  if($found){$rect=$found.Current.BoundingRectangle;if(-not $rect.IsEmpty -and $rect.Width -gt 0){return $found}}
  Start-Sleep -Milliseconds 120
 }while([datetime]::Now -lt $end)
 throw "Timeout: menu item '$name' not found"
}
function StartShelf { $start=[Diagnostics.ProcessStartInfo]::new($app);$start.UseShellExecute=$false;$start.Arguments='--classic';if(![string]::IsNullOrWhiteSpace($env:DSH_HOME)){$start.EnvironmentVariables['DSH_HOME']=$env:DSH_HOME};$start.EnvironmentVariables['PRISMSHELF_DATA']=$testDir;$start.EnvironmentVariables['PRISMSHELF_SOFTWARE_RENDER']='1';$script:process=[Diagnostics.Process]::Start($start);[void]$process.WaitForInputIdle(6000);Start-Sleep -Milliseconds 550; $window=Until { $process.Refresh();if($process.HasExited){throw "App exited: $($process.ExitCode)"};$byPid=[System.Windows.Automation.PropertyCondition]::new($auto::ProcessIdProperty,$process.Id);$byTitle=[System.Windows.Automation.PropertyCondition]::new($auto::NameProperty,'映集 · 图片素材库');$candidate=$auto::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.AndCondition]::new(@($byPid,$byTitle)));if($candidate -and $candidate.Current.NativeWindowHandle -ne 0){$candidate}} 'main window';$script:mainHandle=[IntPtr]$window.Current.NativeWindowHandle;return $window }
function CloseShelf {if (!$process.HasExited){try{if($main){$main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()}}catch{[void]$process.CloseMainWindow()};if (!$process.WaitForExit(3500)){$process.Kill();$process.WaitForExit()}}}
$main=$null
try {
  $main=StartShelf
  $null=Until {(ById $main 'AllCount').Current.Name -match '^[1-9][0-9]*$'} 'read real DSH gallery'
  $total=[int](ById $main 'AllCount').Current.Name
  "Live gallery total=$total"
  $null=Until {($main.FindAll($sub,[System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))|Where-Object {$_.Current.Name -like '查看作品 *'}|Measure-Object).Count -gt 0} 'visible virtualized photo cards'
  Start-Sleep -Milliseconds 650
  Capture $process 'sakura.png'
  $first=$main.FindAll($sub,[System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))|Where-Object {$_.Current.AutomationId -like 'Photo.*' -and !$_.Current.IsOffscreen}|Select-Object -First 1
  $r=$first.Current.BoundingRectangle;[void][ShelfCapture]::SetCursorPos([int]($r.X+30),[int]($r.Y+40));Start-Sleep -Milliseconds 250;Capture $process 'hover.png'
  foreach($size in @(@(900,640,'small.png'),@(1500,950,'large.png'),@(1260,840,''))){[void][ShelfCapture]::SetWindowPos($script:mainHandle,[IntPtr]::Zero,0,0,$size[0],$size[1],6);Start-Sleep -Milliseconds 330;if($size[2]){Capture $process $size[2]}}

  Click (ById $main 'SourceButton')
  $null=Until {ById $main 'ChangeSourceButton'} 'sources section'
  Start-Sleep -Milliseconds 400
  Capture $process 'sources-page.png'
  Click (ById $main 'ChangeSourceButton')
  $null=Until {ById $main 'FolderPath'} 'open source sheet'
  Start-Sleep -Milliseconds 230
  Capture $process 'source.png'
  Text (ById $main 'FolderPath') '?:invalid'
  Click (ById $main 'UseLocalSource')
  $null=Until {(ById $main 'FolderError').Current.Name -match '找不到'} 'inline folder validation'
  Click (ById $main 'CancelSource')
  Click (ById $main 'SettingsTab')
  $null=Until {ById $main 'DensitySlider'} 'settings page'
  Capture $process 'settings.png'
  Click (ById $main 'NavAll')
  Click (ById $main 'MinimalTheme')
  $null=Until {(ById $main 'MinimalTheme').Current.ItemStatus -eq '已启用'} 'live minimal theme'
  Start-Sleep -Milliseconds 450
  Capture $process 'night.png'
  if ((ReadCount $main) -ne "$total / $total 张") { throw 'theme changed catalog' }
  Text (ById $main 'Search') 'prismshelf-no-such-photo-7350'
  $null=Until {(ReadCount $main) -match '^0 /'} 'empty search result'
  Text (ById $main 'Search') ''
  $null=Until {(ReadCount $main) -eq "$total / $total 张"} 'reset search'
  Click (ById $main 'QualityButton')
  $choice=WaitMenuItem '长边 ≥ 3840 px'
  Capture $process 'filter-main.png'
  CaptureMenu $choice
  Click $choice
  $null=Until {(ById $main 'QualityButton').Current.Name -match '3840' } 'select 3840px filter'
  "4K results: $(ReadCount $main)"
  Click (ById $main 'Reset')
  $null=Until {(ReadCount $main) -eq "$total / $total 张"} 'reset filters'
  function PhotoButtons { $main.FindAll($sub,[System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))|Where-Object {$_.Current.AutomationId -like 'Photo.*'} }
  $firstWork = PhotoButtons | Select-Object -First 1
  if (!$firstWork){throw 'Missing first photo card'}
  Click $firstWork
  $viewer=Until {ById $main 'EmbeddedViewer'} 'open embedded viewer'
  $null=Until {(ById $viewer 'Position').Current.Name -match '^1\s+/'} 'first photo'
  $null=Until {!(ById $viewer 'Loading')} 'decode large photo'
  Capture $process 'viewer-closed.png'
  Click (ById $viewer 'InfoButton')
  Start-Sleep -Milliseconds 240
  Capture $process 'viewer.png'
  Click (ById $viewer 'ZoomIn')
  Click (ById $viewer 'ZoomOut')
  $promptSwitch=(ById $viewer 'PromptToggle').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
  $promptSwitch.Toggle()
  $null=Until { ById $viewer 'Prompt' } 'expand prompt'
  $promptSwitch.Toggle()
  $null=Until { !(ById $viewer 'Prompt') } 'collapse prompt'
  Click (ById $viewer 'FullButton')
  $null=Until {(ById $viewer 'FullButton').Current.Name -eq '退出全屏'} 'enter fullscreen'
  Start-Sleep -Milliseconds 250
  Capture $process 'fullscreen.png'
  Click (ById $viewer 'FullButton')
  $null=Until {(ById $viewer 'FullButton').Current.Name -eq '全屏'} 'restore custom titlebar'
  $stateFile=Join-Path $testDir 'library.json'
  $locked=[IO.File]::Open($stateFile,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
  try {
    Text (ById $viewer 'TagInput') '重试后保留'
    Click (ById $viewer 'SaveTagsButton')
    $null=Until {ById $viewer 'RetrySave'} 'inline retry'
    if ((ById $viewer 'TagInput').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -ne '重试后保留'){throw 'tag draft changed'}
    Capture $process 'retry.png'
  } finally {$locked.Dispose()}
  Click (ById $viewer 'RetrySave')
  $null=Until {(ById $viewer 'TagState').Current.Name -eq '已保存'} 'successful retry'
  Click (ById $viewer 'Star')
  Text (ById $viewer 'TagInput') '核验标签，测试作品'
  Click (FindControl $viewer 'name' '保存标签')
  $null=Until {(ById $viewer 'TagState').Current.Name -eq '已保存'} 'persist tag'
  Click (ById $viewer 'Next')
  $null=Until {(ById $viewer 'Position').Current.Name -match '^2\s+/'} 'next photo'
  Click (ById $viewer 'Prev')
  $null=Until {(ById $viewer 'Star').Current.Name -match '已星标'} 'favorite state'
  Click (ById $viewer 'ZoomButton')
  $null=Until {(ById $viewer 'ZoomButton').Current.Name -eq '适应窗口'} 'original size'
  Click (FindControl $viewer 'name' '←  照片墙')
  $null=Until {!(ById $main 'EmbeddedViewer')} 'return to wall'
  $dshRoot=if(![string]::IsNullOrWhiteSpace($env:DSH_HOME)){$env:DSH_HOME}else{Join-Path $env:USERPROFILE '.dsh'}
  $idx=([IO.File]::ReadAllText((Join-Path $dshRoot 'dsh-imagegen\gallery\index.json'))|ConvertFrom-Json).entries | Sort-Object createdAt -Descending
  $target40='Photo.dsh:'+$idx[39].images[0].file
  $target43='Photo.dsh:'+$idx[42].images[0].file
  $wallElement=ById $main 'Wall'
  $sv=$wallElement.FindFirst($sub,[System.Windows.Automation.PropertyCondition]::new($auto::IsScrollPatternAvailableProperty,$true))
  $scrollPattern=$sv.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  foreach($pct in 20,25,28,30,32,35,38,40,45,50){$scrollPattern.SetScrollPercent(-1,$pct);Start-Sleep -Milliseconds 140;$target=ById $wallElement $target40;if($target){break}}
  if(!$target){throw '40th card not found'}
  Click $target
  $viewer=Until {ById $main 'EmbeddedViewer'} '40th print opens'
  $null=Until {(ById $viewer 'Position').Current.Name -match '^40\s+/'} '40th print position'
  foreach($n in 41,42,43){Click (ById $viewer 'Next');$null=Until {(ById $viewer 'Position').Current.Name -match "^$n\s+/"} "next $n"}
  Click (FindControl $viewer 'name' '←  照片墙')
  $null=Until {
    if([ShelfCapture]::SetForegroundWindow($script:mainHandle)){
      ([System.Windows.Automation.AutomationElement]::FocusedElement).Current.AutomationId -eq $target43
    } else {
      $c43=ById $wallElement $target43
      $c43 -and !$c43.Current.IsOffscreen
    }
  } 'restore focus on print 43'
  "PASS opened 40, advanced to 43 and returned to correct card"
  Click (ById $main 'NavStars')
  $null=Until {(ReadCount $main) -match '^1 /'} 'favorite filter'
  Capture $process 'favorites.png'
  Click (ById $main 'TagMenuButton')
  $null=Until {ById $main 'TagAlbums'} 'tag albums'
  Start-Sleep -Milliseconds 250
  Capture $process 'tag-albums.png'
  Click (ById $main 'NavAll')
  Click (ById $main 'SelectButton')
  function SelectionCards { $main.FindAll($sub,[System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))|Where-Object {$_.Current.Name -like '选择作品 *'} }
  $null=Until { @(SelectionCards).Count -ge 2 } 'select mode'
  Click @(SelectionCards)[0]
  $null=Until {(ById $main 'SelectedCount').Current.Name -eq '已选 1 张'} 'select one'
  Click @(SelectionCards)[1]
  $null=Until {(ById $main 'SelectedCount').Current.Name -eq '已选 2 张'} 'select second'
  Capture $process 'multi.png'
  Text (ById $main 'BatchTags') '批量核验'
  Click (ById $main 'ApplyBatch')
  Text (ById $main 'Search') '批量核验'
  $null=Until {(ReadCount $main) -match '^2 /'} 'batch tagging two photos'
  Click (ById $main 'UndoButton')
  $null=Until {(ReadCount $main) -match '^0 /'} 'undo batch tags'
  CloseShelf
  $main=StartShelf
  $null=Until {(ById $main 'StarsCount').Current.Name -eq '1'} 'persist across restart'
  $null=Until {(ById $main 'MinimalTheme').Current.ItemStatus -eq '已启用'} 'theme persistence after restart'
  Click (ById $main 'AnimeTheme')
  $null=Until {(ById $main 'AnimeTheme').Current.ItemStatus -eq '已启用'} 'return to anime theme'
  Text (ById $main 'Search') '核验标签'
  $null=Until {(ReadCount $main) -match '^1 /'} 'search persisted tag'
  Capture $process 'search.png'
  Text (ById $main 'Search') ''
  $null=Until {(ReadCount $main) -eq "$total / $total 张"} 'clear search before yozakura'
  [void][ShelfCapture]::SetWindowPos($script:mainHandle,[IntPtr]::Zero,0,0,1440,880,6)
  Click (ById $main 'YozakuraTheme')
  $null=Until {ById $main 'SpineCover'} 'enter yozakura skin'
  Start-Sleep -Milliseconds 650
  Capture $process 'yozakura-cover.png'
  Click (ById $main 'SpineChapters')
  $null=Until {ById $main 'ChaptersGrid'} 'yozakura chapters'
  Start-Sleep -Milliseconds 500
  Capture $process 'yozakura-chapters.png'
  Click (ById $main 'SpineRecent')
  $null=Until {ById $main 'WallTitle'} 'yozakura wall'
  Start-Sleep -Milliseconds 550
  Capture $process 'yozakura-wall.png'
  Click (ById $main 'WallIndexBtn')
  $null=Until {ById $main 'IndexSearchInput'} 'yozakura index'
  Start-Sleep -Milliseconds 220
  Capture $process 'yozakura-index.png'
  Click (FindControl $main 'name' '× 关闭')
  $yPlate = $main.FindAll($sub,[System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))|Where-Object {$_.Current.AutomationId -like 'YozakuraPlate.*'}|Select-Object -First 1
  if (!$yPlate){throw 'Missing Yozakura plate'}
  Click $yPlate
  $yViewer=Until {ById $main 'EmbeddedViewer'} 'yozakura viewer'
  $null=Until {!(ById $yViewer 'Loading')} 'yozakura viewer decoded'
  Start-Sleep -Milliseconds 250
  Capture $process 'yozakura-viewer.png'
  Click (ById $yViewer 'BackButton')
  $null=Until {!(ById $main 'EmbeddedViewer')} 'return from yozakura viewer'
  Click (ById $main 'SpineColophon')
  $null=Until {ById $main 'ColophonNumber'} 'yozakura colophon'
  Start-Sleep -Milliseconds 300
  Capture $process 'yozakura-colophon.png'
  Click (ById $main 'ColophonSakuraBtn')
  $null=Until {(ById $main 'AnimeTheme').Current.ItemStatus -eq '已启用'} 'return to sakura from yozakura'
  CloseShelf
  $fixtures=Join-Path $testDir 'fixtures'
  $nested=Join-Path $fixtures 'nested'
  [void][IO.Directory]::CreateDirectory($nested)
  $samplePath=Join-Path $nested 'sample.png'
  $sample=[Drawing.Bitmap]::new(270,480)
  try {$sample.Save($samplePath,[Drawing.Imaging.ImageFormat]::Png)} finally {$sample.Dispose()}
  $statePath=Join-Path $testDir 'library.json'
  $state=[IO.File]::ReadAllText($statePath) | ConvertFrom-Json
  $state.Folder=$fixtures
  [IO.File]::WriteAllText($statePath,($state | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
  $main=StartShelf
  $null=Until {(ReadCount $main) -eq '1 / 1 张'} 'recursive folder scan'
  Copy-Item -LiteralPath $samplePath -Destination (Join-Path $fixtures 'copy.png')
  $null=Until {(ReadCount $main) -eq '2 / 2 张'} 'automatic folder watcher'
  Click (ById $main 'ShapeButton')
  Click (WaitMenuItem '竖屏')
  $null=Until {(ReadCount $main) -eq '2 / 2 张' -and (ById $main 'ShapeButton').Current.Name -match '竖屏'} 'actual pixel dimensions'
  CloseShelf
  $mockDsh=Join-Path $testDir 'fake-dsh'
  $mockGallery=Join-Path $mockDsh 'dsh-imagegen\gallery'
  $mockImages=Join-Path $mockGallery 'images'
  [void][IO.Directory]::CreateDirectory($mockImages)
  $mockIndex=Join-Path $mockGallery 'index.json'
  [IO.File]::WriteAllText($mockIndex,'{"entries":[]}')
  $state.Folder=$null
  [IO.File]::WriteAllText($statePath,($state | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
  $env:DSH_HOME=$mockDsh
  $main=StartShelf
  $null=Until {(ReadCount $main) -eq '0 / 0 张'} 'empty gallery'
  Capture $process 'empty.png'
  Copy-Item -LiteralPath $samplePath -Destination (Join-Path $mockImages 'generated.png')
  [IO.File]::WriteAllText($mockIndex,'{"entries":[{"id":"simulated","prompt":"Generated sample","images":[{"file":"generated.png"},{"file":"missing.png"}]}]}')
  $null=Until {(ReadCount $main) -eq '1 / 1 张'} 'automatic gallery refresh'
  $null=Until {(ById $main 'Status').Current.Name -match '1 项缺失'} 'missing file tolerance'
  [IO.File]::WriteAllText($mockIndex,'{')
  $null=Until {(ById $main 'Status').Current.Name -match '读取失败'} 'partial index write'
  if((ReadCount $main) -ne '1 / 1 张'){throw 'lost last good catalog'}
  [IO.File]::WriteAllText($mockIndex,'{"entries":[]}')
  $null=Until {(ReadCount $main) -eq '0 / 0 张'} 'recover from partial write'
  "PASS browsing, filtering, batch tagging, restart persistence, recursive folders, automatic source updates and recovery. Output=$testDir"
} finally {if($process){CloseShelf}}
