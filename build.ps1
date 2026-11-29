# 构建 Sakura Gallery 单文件版本。
# 当前发布物归档在版本目录 dist/V003-cel/。
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

dotnet publish (Join-Path $root 'PrismShelf.csproj') `
    -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:EnableSingleFileAnalyzer=false `
    -p:_RequiresILLinkPack=false `
    -o (Join-Path $root 'dist\V003-cel') `
    --nologo

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "已输出到 dist\V003-cel\映集.exe"
