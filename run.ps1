# 启动客户端；dist 中没有产物时先构建。
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'dist\映集.exe'

if (-not (Test-Path -LiteralPath $exe)) {
    & (Join-Path $root 'build.ps1')
}

Start-Process -FilePath $exe
