# 启动客户端；默认先发布当前源码，避免复用过期的 dist 或 bin 产物。
[CmdletBinding(DefaultParameterSetName = 'Atelier')]
param(
    [Parameter(ParameterSetName = 'Atelier')][switch] $Atelier,
    [Parameter(ParameterSetName = 'Atelier')][string] $Dir,
    [Parameter(ParameterSetName = 'Studio', Mandatory)][switch] $Studio,
    [Parameter(ParameterSetName = 'Classic', Mandatory)][switch] $Classic,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'dist\atelier\映集.exe'
$build = Join-Path $root 'build.ps1'

if (-not $NoBuild) {
    & $build
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
elseif (-not (Test-Path -LiteralPath $exe)) {
    throw "找不到发布程序 $exe。请移除 -NoBuild 或先运行 build.ps1。"
}

$arguments = switch ($PSCmdlet.ParameterSetName) {
    'Studio' { '--studio' }
    'Classic' { '--classic' }
    default {
        if ([string]::IsNullOrWhiteSpace($Dir)) {
            '--atelier'
        } else {
            # Windows 命令行会合并引号前的反斜杠：把结尾的反斜杠翻倍。
            '--atelier --dir "' + [regex]::Replace($Dir, '(\\+)\z', '$1$1') + '"'
        }
    }
}
Write-Host "启动 $exe $arguments"
Start-Process -FilePath $exe -WorkingDirectory $root -ArgumentList $arguments
