# 启动客户端；dist 中没有产物时先构建。
[CmdletBinding()]
param(
    [switch] $Atelier,
    [string] $Dir
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'dist\V003-cel\映集.exe'

if (-not (Test-Path -LiteralPath $exe)) {
    & (Join-Path $root 'build.ps1')
}

$argsList = @()
if ($Atelier) {
    $argsList += '--atelier'
    if ($PSBoundParameters.ContainsKey('Dir') -and -not [string]::IsNullOrWhiteSpace($Dir)) {
        $argsList += @('--dir', $Dir)
    }
}

if ($argsList.Count -gt 0) {
    Start-Process -FilePath $exe -ArgumentList $argsList
} else {
    Start-Process -FilePath $exe
}
