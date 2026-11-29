$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class YozCapture {
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr hdc, uint flag);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w, out Box rect);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
 [StructLayout(LayoutKind.Sequential)] public struct Box {public int left,top,right,bottom;}
}
'@
[void][YozCapture]::SetProcessDPIAware()
$env:PRISMSHELF_CLASSIC='1'
$repo = Split-Path -Parent $PSScriptRoot
$app = Join-Path $repo 'dist\V003-cel\映集.exe'
$run = Join-Path $PSScriptRoot ('runs\yoz-inspect-' + (Get-Date -Format 'HHmmss'))
[void][IO.Directory]::CreateDirectory($run)
$env:PRISMSHELF_DATA = $run
$state = '{"Appearance":"yozakura","RowHeight":190,"CompactCover":false,"PetalsEnabled":true,"Favorites":[],"Tags":{}}'
[IO.File]::WriteAllText((Join-Path $run 'library.json'), $state, (New-Object System.Text.UTF8Encoding($false)))

$auto = [System.Windows.Automation.AutomationElement]
$sub = [System.Windows.Automation.TreeScope]::Descendants
function ById($root, $id) {
  $root.FindFirst($sub, [System.Windows.Automation.PropertyCondition]::new($auto::AutomationIdProperty, $id))
}
function Until([scriptblock]$action, [string]$message) {
  $end = [datetime]::Now.AddSeconds(12)
  do { $result = &$action; if ($result) { return $result }; Start-Sleep -Milliseconds 120 } while ([datetime]::Now -lt $end)
  throw "Timeout: $message"
}
function Click($element) { if (!$element) { throw 'Missing button' }; $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Text($element, $value) { $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value) }
function Buttons($root) { $root.FindAll($sub, [System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)) }
function ByName($root, $name) {
  $root.FindFirst($sub, [System.Windows.Automation.PropertyCondition]::new($auto::NameProperty, $name))
}
function Capture($name) {
  $r = New-Object YozCapture+Box
  [void][YozCapture]::GetWindowRect($script:mainHandle, [ref]$r)
  $bmp = [Drawing.Bitmap]::new($r.right - $r.left, $r.bottom - $r.top)
  $g = [Drawing.Graphics]::FromImage($bmp)
  $dc = $g.GetHdc()
  try { if (![YozCapture]::PrintWindow($script:mainHandle, $dc, 2)) { throw 'Window rendering failed' } } finally { $g.ReleaseHdc($dc); $g.Dispose() }
  $bmp.Save((Join-Path $run $name)); $bmp.Dispose()
  "shot $name"
}
function Plates { Buttons $main | Where-Object { $_.Current.AutomationId -like 'YozakuraPlate.*' } }
function StartShelf {
  $start = [Diagnostics.ProcessStartInfo]::new($app)
  $start.UseShellExecute = $false
  $start.EnvironmentVariables['PRISMSHELF_DATA'] = $run
  $start.EnvironmentVariables['PRISMSHELF_SOFTWARE_RENDER'] = '1'
  $script:process = [Diagnostics.Process]::Start($start)
  [void]$process.WaitForInputIdle(6000)
  Start-Sleep -Milliseconds 600
  $window = Until {
    $process.Refresh()
    if ($process.HasExited) { throw "App exited: $($process.ExitCode)" }
    $byPid = [System.Windows.Automation.PropertyCondition]::new($auto::ProcessIdProperty, $process.Id)
    $byTitle = [System.Windows.Automation.PropertyCondition]::new($auto::NameProperty, '映集 · 图片素材库')
    $candidate = $auto::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.AndCondition]::new(@($byPid, $byTitle)))
    if ($candidate -and $candidate.Current.NativeWindowHandle -ne 0) { $candidate }
  } 'main window'
  $script:mainHandle = [IntPtr]$window.Current.NativeWindowHandle
  $window
}
function CloseShelf {
  if ($process -and !$process.HasExited) {
    try { $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { [void]$process.CloseMainWindow() }
    if (!$process.WaitForExit(3500)) { $process.Kill(); $process.WaitForExit() }
  }
}

$process = $null
$main = $null
try {
  $main = StartShelf
  $null = Until { ById $main 'SpineCover' } 'yozakura skin loaded'
  [void][YozCapture]::SetWindowPos($script:mainHandle, [IntPtr]::Zero, 0, 0, 1440, 880, 6)
  Start-Sleep -Milliseconds 900
  Capture '01-cover-1440.png'

  Click (ById $main 'SpineRecent')
  $null = Until { (ById $main 'WallTitle').Current.Name -eq '全卷' } 'recent wall'
  Start-Sleep -Milliseconds 600
  Capture '02-wall-1440.png'

  $plate = Plates | Select-Object -First 1
  if (!$plate) { throw 'No plate found' }
  $r = $plate.Current.BoundingRectangle
  [void][YozCapture]::SetCursorPos([int]($r.X + 80), [int]($r.Y + 100))
  Start-Sleep -Milliseconds 500
  Capture '03-wall-hover.png'

  $seal = Buttons $main | Where-Object { $_.Current.Name -like '钤印 *' } | Select-Object -First 1
  if (!$seal) { throw 'Hover seal button missing' }
  Click $seal
  Start-Sleep -Milliseconds 500
  Capture '04-wall-sealed.png'

  Click (ById $main 'WallSelectBtn')
  Start-Sleep -Milliseconds 350
  $cards = Plates
  Click ($cards | Select-Object -First 1)
  Start-Sleep -Milliseconds 250
  $cards = Plates
  Click ($cards | Select-Object -Skip 1 -First 1)
  Start-Sleep -Milliseconds 350
  Capture '05-select-empty-note.png'
  Text (ById $main 'YozakuraBatchInput') '春日小径'
  Start-Sleep -Milliseconds 200
  Capture '06-select-typed.png'
  Click (ByName $main '取消')
  Start-Sleep -Milliseconds 250

  Click (ById $main 'WallIndexBtn')
  $null = Until { ById $main 'IndexSearchInput' } 'index overlay'
  Start-Sleep -Milliseconds 250
  Capture '07-index.png'
  Click (ByName $main '竖屏')
  Start-Sleep -Milliseconds 300
  Capture '08-index-vertical.png'
  Click (ById $main 'ApplyIndexBtn')
  $null = Until { (ById $main 'WallMeta').Current.Name -like 'INDEX*' } 'filtered wall'
  Start-Sleep -Milliseconds 600
  Capture '09-wall-filtered.png'
  Click (ById $main 'WallResetFilter')
  Start-Sleep -Milliseconds 600

  [void][YozCapture]::SetWindowPos($script:mainHandle, [IntPtr]::Zero, 0, 0, 980, 680, 6)
  Start-Sleep -Milliseconds 700
  Capture '10-narrow-wall.png'
  Click (ById $main 'SpineCover')
  Start-Sleep -Milliseconds 500
  Capture '11-narrow-cover.png'
  Click (ById $main 'SpineChapters')
  Start-Sleep -Milliseconds 500
  Capture '12-narrow-chapters.png'
  Click (ById $main 'SpineRecent')
  Start-Sleep -Milliseconds 400
  $plate = Plates | Select-Object -First 1
  Click $plate
  $viewer = Until { ById $main 'EmbeddedViewer' } 'viewer'
  $null = Until { !(ById $viewer 'Loading') } 'viewer decoded'
  Start-Sleep -Milliseconds 300
  Capture '13-narrow-viewer.png'
  Click (ById $viewer 'InfoButton')
  Start-Sleep -Milliseconds 300
  Capture '14-narrow-viewer-closed.png'
  Click (ById $viewer 'InfoButton')
  Start-Sleep -Milliseconds 250
  Click (ById $viewer 'BackButton')
  $null = Until { !(ById $main 'EmbeddedViewer') } 'leave viewer'
  Start-Sleep -Milliseconds 400

  [void][YozCapture]::SetWindowPos($script:mainHandle, [IntPtr]::Zero, 0, 0, 1720, 980, 6)
  Start-Sleep -Milliseconds 800
  Capture '15-wide-wall.png'
  Click (ById $main 'SpineCover')
  Start-Sleep -Milliseconds 600
  Capture '16-wide-cover.png'
  Click (ById $main 'SpineChapters')
  Start-Sleep -Milliseconds 600
  Capture '17-wide-chapters.png'

  "OK -> $run"
}
finally { CloseShelf }
