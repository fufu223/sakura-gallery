<#
.SYNOPSIS
检查全仓分包登记、相对文档链接及设计版本的页面修订。
.PARAMETER Root
待检查的仓库根目录，默认从脚本所在位置定位。
.PARAMETER Id
只查询一个稳定包号及其负责的路径。
.PARAMETER RequireOutputs
交付发布物时同时检查登记的输出已生成且非空。
.NOTES
需要 Windows PowerShell 5.1 或 Windows 上的 PowerShell 7。成功退出 0，失败退出 1。
#>
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [string] $Root,
    [Parameter(ParameterSetName = 'Lookup', Mandatory)][string] $Id,
    [Parameter(ParameterSetName = 'Check')][switch] $RequireOutputs
)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$idPattern = '^(CMP|DOC|VER|RES|REL)-(?!000)[0-9]{3}\z'
$ignored = @('.git', '.idea', '.vs', 'bin', 'obj', 'src/.idea', 'src/bin', 'src/obj', 'dist', 'verify/runs')

function Assert-Id($Value, $Table) {
    if ($Value -isnot [string] -or $Value -cnotmatch $idPattern) { throw "包号格式无效：$Value" }
    if ($Table.ContainsKey($Value)) { throw "包号冲突：$Value" }
    $Table[$Value] = $true
}

function Register-Path([string] $Owner, $Value, [switch] $OutputPath) {
    if ($Value -isnot [string] -or $Value -cnotmatch '^[^/\\:*?"<>|\x00-\x1f]+(?:/[^/\\:*?"<>|\x00-\x1f]+)*/?\z' -or
        $Value -match '(?:^|/)\.{1,2}(?:/|$)') { throw "$Owner 路径格式无效：$Value" }
    $key = $Value.TrimEnd('/')
    foreach ($other in $owners.Keys) {
        if ($key -eq $other -or $key.StartsWith("$other/", [StringComparison]::OrdinalIgnoreCase) -or
            $other.StartsWith("$key/", [StringComparison]::OrdinalIgnoreCase)) {
            throw "路径归属冲突：$Owner $Value 与 $($owners[$other]) $other"
        }
    }
    $owners[$key] = $Owner
    $full = Join-Path $rootPath $key
    if ($OutputPath) {
        if ($Owner -cnotlike 'REL-*' -or !$Value.StartsWith('dist/') -or $Value.EndsWith('/')) { throw "$Owner 发布物路径无效：$Value" }
        if ($RequireOutputs -and (![IO.File]::Exists($full) -or (Get-Item -LiteralPath $full).Length -eq 0)) { throw "发布物缺失或为空：$Value" }
    } elseif ($Value.EndsWith('/')) {
        if (![IO.Directory]::Exists($full)) { throw "$Owner 目录不存在：$Value" }
    } elseif (![IO.File]::Exists($full)) { throw "$Owner 文件不存在：$Value" }
}

function Get-SourceFile([string] $Directory, [string] $Prefix) {
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
        $relative = $Prefix + $entry.Name
        if ($relative -in $ignored) { continue }
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "仓库路径为重解析点：$relative" }
        if ($entry.PSIsContainer) {
            Get-SourceFile $entry.FullName ($relative + '/')
        } elseif ($relative -notlike '*.user' -and $relative -notlike '*.suo') { $relative }
    }
}

# 治理文档采用行内 Markdown 链接。跳过示例代码，按文档所在目录解析相对目标。
function Check-Document([string] $Relative) {
    $document = Join-Path $rootPath $Relative
    $document = [IO.Path]::GetFullPath($document)
    $links[$document] = @{}
    $directory = Split-Path -Parent $document
    $fence = ''
    $number = 0
    foreach ($line in [IO.File]::ReadLines($document, $utf8)) {
        $number++
        if ($line -match '^ {0,3}(`{3,}|~{3,})(.*)$') {
            if (!$fence) { $fence = $Matches[1] }
            elseif ($Matches[1].StartsWith($fence) -and !$Matches[2].Trim()) { $fence = '' }
            continue
        }
        if ($fence) { continue }
        $prose = $line -replace '(?<!`)(`+)(?!`).*?(?<!`)\1(?!`)', ''
        foreach ($match in [regex]::Matches($prose, '\[[^\]]*\]\(\s*(?:<([^>]+)>|([^\s)]+))(?:\s+"[^"]*")?\s*\)')) {
            $href = $match.Groups[1].Value + $match.Groups[2].Value
            if ($href -match '^[a-z][a-z0-9+.-]*:' -or $href.StartsWith('#')) { continue }
            $path = [Uri]::UnescapeDataString(($href -split '[#?]', 2)[0])
            $target = [IO.Path]::GetFullPath((Join-Path $directory $path))
            if (!$target.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $target)) {
                throw "文档断链：${Relative}:$number -> $href"
            }
            $links[$document][$target] = $true
        }
    }
}

function Get-DesignFolders([IO.DirectoryInfo] $Parent, [string] $Pattern, [string[]] $AllowedFiles) {
    $ids = @{}
    $folders = @(foreach ($entry in Get-ChildItem -LiteralPath $Parent.FullName -Force) {
        if (!$entry.PSIsContainer -and $entry.Name -cin $AllowedFiles) { continue }
        if (!$entry.PSIsContainer -or $entry.Name -cnotmatch $Pattern) { throw "设计目录格式无效：$($entry.FullName)" }
        $key = $Matches[1]
        if ($ids.ContainsKey($key)) { throw "设计编号冲突：$($Parent.Name)/$key" }
        $ids[$key] = $true
        $entry
    })
    if (!$folders.Count) { throw "设计目录缺少子目录：$($Parent.FullName)" }
    $folders
}

function Read-ImageEntry([IO.FileInfo] $Image, [string] $Key) {
    $stream = $Image.OpenRead()
    try {
        try { $decoded = [Drawing.Image]::FromStream($stream, $false, $true) }
        catch { throw "设计图解码失败：$Key" }
        try {
            $format = if ($Image.Extension -ceq '.png') { [Drawing.Imaging.ImageFormat]::Png } else { [Drawing.Imaging.ImageFormat]::Jpeg }
            if ($decoded.RawFormat.Guid -ne $format.Guid) { throw "设计图格式与扩展名不符：$Key" }
            $width = $decoded.Width
            $height = $decoded.Height
        } finally { $decoded.Dispose() }
        $stream.Position = 0
        $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
        [pscustomobject]@{ hash = $hash; bytes = $stream.Length; width = $width; height = $height }
    } finally { $stream.Dispose() }
}

function Check-Version([IO.DirectoryInfo] $Version) {
    $plan = Join-Path $Version.FullName 'README.md'
    if (![IO.File]::Exists($plan) -or [string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($plan, $utf8))) { throw "版本缺少方案：$($Version.Name)" }
    $images = @{}
    foreach ($page in Get-DesignFolders $Version '^(P[0-9]{2})-[a-z0-9]+(?:-[a-z0-9]+)*\z' @('README.md','manifest.tsv','REVIEW.md')) {
        $revisions = @(Get-DesignFolders $page '^(r(?!00)[0-9]{2})\z' @())
        if ('r01' -cnotin $revisions.Name) { throw "页面缺少 r01：$($page.FullName)" }
        foreach ($revision in $revisions) {
            $key = "$($page.Name)/$($revision.Name)"
            $pictures = @(Get-ChildItem -LiteralPath $revision.FullName -File -Force | Where-Object { $_.Name -cmatch '^screen\.(png|jpg)\z' })
            if ($pictures.Count -ne 1) { throw "修订需要唯一主图 screen.png 或 screen.jpg：$key" }
            $entryKey = "$key/$($pictures[0].Name)"
            $images[$entryKey] = Read-ImageEntry $pictures[0] $entryKey
        }
    }
    $manifest = Join-Path $Version.FullName 'manifest.tsv'
    if (![IO.File]::Exists($manifest)) { throw "版本缺少 manifest.tsv：$($Version.Name)" }
    $lines = [IO.File]::ReadAllLines($manifest, $utf8)
    if (!$lines.Count -or $lines[0] -cne "path`tsha256`tbytes`twidth`theight") { throw "图清单表头无效：$manifest" }
    $seen = @{}
    foreach ($line in $lines | Select-Object -Skip 1) {
        $row = $line -split "`t"
        $key = $row[0]
        if ($row.Count -ne 5 -or !$images.ContainsKey($key) -or $key -cnotin $images.Keys -or $seen.ContainsKey($key)) { throw "图清单路径无效或重复：$manifest -> $key" }
        $seen[$key] = $true
        $actual = $images[$key]
        if ($row[1] -ne $actual.hash -or $row[2] -cne [string]$actual.bytes -or $row[3] -cne [string]$actual.width -or $row[4] -cne [string]$actual.height) {
            throw "图清单哈希、字节数或尺寸不符：$($Version.Name)/$key"
        }
    }
    if ($seen.Count -ne $images.Count) { throw "主图缺少清单登记：$((@($images.Keys | Where-Object { !$seen.ContainsKey($_) })) -join ', ')" }
    foreach ($key in $images.Keys) {
        $picturePath = [IO.Path]::GetFullPath((Join-Path $Version.FullName $key))
        if (!$links[$plan].ContainsKey($picturePath)) { throw "版本方案缺少主图链接：$($Version.Name)/$key" }
    }
    $images.Count
}

try {
    if (!$Root) { $Root = Join-Path $PSScriptRoot '../..' }
    $rootPath = (Get-Item -LiteralPath $Root).FullName
    $rootPrefix = $rootPath.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $catalog = [IO.File]::ReadAllText((Join-Path $rootPath '.agent/packages.json'), $utf8) | ConvertFrom-Json
    if ($catalog.schema -ne 1 -or $catalog.packages -isnot [array] -or !$catalog.packages.Count -or $catalog.retired -isnot [array]) { throw '分包清单结构无效。' }
    $ids = @{}
    $owners = @{}
    foreach ($value in $catalog.retired) { Assert-Id $value $ids }
    foreach ($package in $catalog.packages) {
        Assert-Id $package.id $ids
        if ([string]::IsNullOrWhiteSpace($package.name) -or $package.paths -isnot [array] -or !$package.paths.Count) { throw "$($package.id) 缺少名称或路径。" }
        foreach ($path in $package.paths) { Register-Path $package.id $path }
        if ($package.PSObject.Properties['outputs']) {
            if ($package.outputs -isnot [array]) { throw "$($package.id) 发布物清单应为数组。" }
            foreach ($output in $package.outputs) { Register-Path $package.id $output -OutputPath }
        }
    }
    if ($Id) {
        $found = $catalog.packages | Where-Object { $_.id -eq $Id }
        if (!$found) { throw "未找到在用包号：$Id" }
        $found | ConvertTo-Json -Depth 3
        exit 0
    }
    $links = @{}
    $sourceFiles = @(Get-SourceFile $rootPath '')
    foreach ($relative in $sourceFiles) {
        $key = $relative
        while (!$owners.ContainsKey($key) -and $key.Contains('/')) { $key = $key.Substring(0, $key.LastIndexOf('/')) }
        if (!$owners.ContainsKey($key)) { throw "文件未登记分包：$relative" }
        if ($relative.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase)) { Check-Document $relative }
    }
    Add-Type -AssemblyName System.Drawing
    $versions = @(Get-DesignFolders (Get-Item -LiteralPath (Join-Path $rootPath 'design/versions')) '^(V(?!000)[0-9]{3})-[a-z0-9]+(?:-[a-z0-9]+)*\z' @())
    if ($versions.Count -ne 1) { throw '当前分支只能保留一个设计版本。' }
    $version = $versions[0]
    $evidenceRoot = Join-Path $rootPath 'verify/evidence'
    if ([IO.Directory]::Exists($evidenceRoot)) {
        foreach ($entry in Get-ChildItem -LiteralPath $evidenceRoot -Force) {
            if (!$entry.PSIsContainer -or $entry.Name -cne $version.Name) {
                throw "实机证据不属于当前设计版本：$($entry.Name)"
            }
        }
    }
    $imageCount = Check-Version $version
    "通过：$($catalog.packages.Count) 个在用分包，$($catalog.retired.Count) 个退役号，$($sourceFiles.Count) 个仓库文件，$($versions.Count) 个设计版本，$imageCount 个页面修订。"
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
