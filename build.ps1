# 构建 Sakura Gallery 单文件版本。
# 产物固定写入 dist/，不再产生 release-v2、release-final 这类并行目录。
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

dotnet publish (Join-Path $root 'PrismShelf.csproj') `
    -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:EnableSingleFileAnalyzer=false `
    -p:_RequiresILLinkPack=false `
    -o (Join-Path $root 'dist') `
    --nologo

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "已输出到 dist\映集.exe"
