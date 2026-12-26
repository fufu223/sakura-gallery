#requires -Version 5.1
<#
.SYNOPSIS
构建或启动映集桌面客户端（画集艺术室与轻小说文库）。
.DESCRIPTION
默认发布当前源码并启动画集艺术室。使用 -Build 只构建发布包，使用 -NoBuild 复用已有发布物。
.PARAMETER Build
只执行 Windows x64 框架依赖单文件发布，不启动应用。
.PARAMETER Atelier
显式指定启动画集艺术室（默认行为）。
.PARAMETER Dir
为艺术室指定只读图片目录。
.PARAMETER NoBuild
复用已有发布物，跳过发布步骤。
#>
[CmdletBinding(DefaultParameterSetName = 'Atelier')]
param(
    [Parameter(ParameterSetName = 'Build', Mandatory)]
    [switch] $Build,
    [Parameter(ParameterSetName = 'Atelier')]
    [switch] $Atelier,
    [Parameter(ParameterSetName = 'Atelier')]
    [string] $Dir,
    [Parameter(ParameterSetName = 'Atelier')]
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\PrismShelf.csproj'
$publishDirectory = Join-Path $root 'dist\atelier'
$exe = Join-Path $publishDirectory '映集.exe'

function Publish-Gallery {
    dotnet publish $project `
        -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true `
        -p:EnableSingleFileAnalyzer=false `
        -p:_RequiresILLinkPack=false `
        -o $publishDirectory `
        --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "已输出到 $exe"
}

if ($PSCmdlet.ParameterSetName -eq 'Build') {
    Publish-Gallery
    exit 0
}

if (-not $NoBuild) {
    Publish-Gallery
} elseif (-not [IO.File]::Exists($exe)) {
    throw "找不到发布程序 $exe。请移除 -NoBuild 或先执行 gallery.ps1 -Build。"
}

$applicationArguments = @('--atelier')
if (-not [string]::IsNullOrWhiteSpace($Dir)) {
    $applicationArguments += '--dir'
    $applicationArguments += $Dir
}
$quotedArguments = foreach ($argument in $applicationArguments) {
    if ($argument -match '[\s"]') {
        # Windows 的参数解析会合并结束引号前的反斜杠。
        '"' + ($argument -replace '(\\*)"', '$1$1\"' -replace '(\\+)\z', '$1$1') + '"'
    } else {
        $argument
    }
}
$argumentLine = $quotedArguments -join ' '
Write-Host "启动 $exe $argumentLine"
Start-Process -FilePath $exe -WorkingDirectory $root -ArgumentList $argumentLine