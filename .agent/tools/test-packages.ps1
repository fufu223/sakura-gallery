<#
.SYNOPSIS
在临时仓库中运行分包校验的正例及逐项破坏的反例。
.NOTES
需要 Windows PowerShell 5.1 或 Windows 上的 PowerShell 7。所有预期退出码及诊断都匹配时返回 0。
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$validator = Join-Path $PSScriptRoot 'packages.ps1'
$utf8 = [Text.UTF8Encoding]::new($false)
$runName = 'sakura-packages-' + [guid]::NewGuid().ToString('N')
$tempDirectory = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$suite = Join-Path $tempDirectory $runName

function Write-FixtureText([string] $Relative, [string] $Text) {
    [IO.File]::WriteAllText((Join-Path $fixture $Relative), $Text, $utf8)
}

function Write-Catalog {
    Write-FixtureText '.agent/packages.json' ($catalog | ConvertTo-Json -Depth 5)
}

function Run-Case([string] $Name, [scriptblock] $Change, [string] $Expected, [switch] $RequireOutputs) {
    $fixture = Join-Path $suite $Name
    $version = Join-Path $fixture 'design/versions/V003-cel'
    $revision = Join-Path $version 'P01-home/r01'
    [void][IO.Directory]::CreateDirectory($revision)
    [void][IO.Directory]::CreateDirectory((Join-Path $fixture '.agent'))
    $catalog = @{
        schema = 1
        retired = @('DOC-099')
        packages = @(
            @{ id = 'DOC-001'; name = '方案'; paths = @('design/') },
            @{ id = 'DOC-002'; name = '登记'; paths = @('.agent/packages.json') },
            @{ id = 'REL-001'; name = '发布'; paths = @('build.ps1'); outputs = @('dist/demo.exe') }
        )
    }
    Write-Catalog
    Write-FixtureText 'build.ps1' '# sample'
    Write-FixtureText 'design/versions/V003-cel/README.md' "# 方案`n[首页](P01-home/r01/screen.png)"
    $picture = Join-Path $revision 'screen.png'
    $bitmap = [Drawing.Bitmap]::new(2, 3)
    try { $bitmap.Save($picture, [Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
    $header = "path`tsha256`tbytes`twidth`theight"
    $manifest = 'design/versions/V003-cel/manifest.tsv'
    $row = "P01-home/r01/screen.png`t$((Get-FileHash $picture).Hash)`t$((Get-Item $picture).Length)`t2`t3"
    Write-FixtureText $manifest "$header`n$row`n"
    & $Change
    $diagnostic = [IO.StringWriter]::new()
    $previous = [Console]::Error
    try {
        [Console]::SetError($diagnostic)
        $result = & $validator -Root $fixture -RequireOutputs:$RequireOutputs
        $code = $LASTEXITCODE
    } finally { [Console]::SetError($previous) }
    $detail = $diagnostic.ToString()
    $diagnostic.Dispose()
    if ((!$Expected -and $code -ne 0) -or ($Expected -and ($code -eq 0 -or !$detail.Contains($Expected)))) {
        throw "用例 $Name 失败（实际退出 $code，预期诊断 '$Expected'）：$detail $result"
    }
    "PASS $Name (exit $code)"
}

try {
    Add-Type -AssemblyName System.Drawing
    [void][IO.Directory]::CreateDirectory($suite)
    Run-Case 'valid' {}
    Run-Case 'two-revisions' {
        $next = [IO.Directory]::CreateDirectory((Join-Path $version 'P01-home/r02'))
        [IO.File]::Copy($picture, (Join-Path $next.FullName 'screen.png'))
        Write-FixtureText 'design/versions/V003-cel/README.md' '[r01](P01-home/r01/screen.png) [r02](P01-home/r02/screen.png)'
        Write-FixtureText $manifest "$header`n$row`n$($row.Replace('/r01/', '/r02/'))`n"
    }
    Run-Case 'jpeg' {
        $jpg = Join-Path $revision 'screen.jpg'
        $bitmap = [Drawing.Bitmap]::new(2, 3)
        try { $bitmap.Save($jpg, [Drawing.Imaging.ImageFormat]::Jpeg) } finally { $bitmap.Dispose() }
        [IO.File]::Delete($picture)
        Write-FixtureText 'design/versions/V003-cel/README.md' '[r01](P01-home/r01/screen.jpg)'
        Write-FixtureText $manifest "$header`nP01-home/r01/screen.jpg`t$((Get-FileHash $jpg).Hash)`t$((Get-Item $jpg).Length)`t2`t3`n"
    }
    Run-Case 'retired-id' { $catalog.packages[0].id = 'DOC-099'; Write-Catalog } '包号冲突'
    Run-Case 'duplicate-id' { $catalog.packages[0].id = 'DOC-002'; Write-Catalog } '包号冲突'
    Run-Case 'invalid-id' { $catalog.packages[0].id = 'DOC-3'; Write-Catalog } '包号格式无效'
    Run-Case 'no-path' { $catalog.packages[0].paths = @(); Write-Catalog } '缺少名称或路径'
    Run-Case 'stale-path' { $catalog.packages[0].paths = @('missing/'); Write-Catalog } '目录不存在'
    Run-Case 'overlap' { $catalog.packages[1].paths += 'design/versions/'; Write-Catalog } '路径归属冲突'
    Run-Case 'unowned' { Write-FixtureText 'unowned.txt' 'sample' } '文件未登记分包'
    Run-Case 'missing-plan-link' { Write-FixtureText 'design/versions/V003-cel/README.md' '# 方案' } '版本方案缺少主图链接'
    Run-Case 'bad-link' { Write-FixtureText 'design/versions/V003-cel/README.md' '[首页](missing.md)' } '文档断链'
    Run-Case 'duplicate-version' { [void][IO.Directory]::CreateDirectory((Join-Path $fixture 'design/versions/V003-new')) } '设计编号冲突'
    Run-Case 'mixed-versions' { [void][IO.Directory]::CreateDirectory((Join-Path $fixture 'design/versions/V004-new')) } '只能保留一个设计版本'
    Run-Case 'mixed-evidence' { [void][IO.Directory]::CreateDirectory((Join-Path $fixture 'verify/evidence/V004-new')) } '实机证据不属于当前设计版本'
    Run-Case 'duplicate-page' { [void][IO.Directory]::CreateDirectory((Join-Path $version 'P01-viewer')) } '设计编号冲突'
    Run-Case 'bad-revision' { [void][IO.Directory]::CreateDirectory((Join-Path $version 'P01-home/r1')) } '设计目录格式无效'
    Run-Case 'missing-screen' { [void][IO.Directory]::CreateDirectory((Join-Path $version 'P01-home/r02')) } '修订需要唯一主图'
    Run-Case 'double-screen' { [IO.File]::Copy($picture, (Join-Path $revision 'screen.jpg')) } '修订需要唯一主图'
    Run-Case 'invalid-image' { [IO.File]::WriteAllText($picture, 'sample') } '设计图解码失败'
    Run-Case 'wrong-format' {
        $bitmap = [Drawing.Bitmap]::new(2, 3)
        try { $bitmap.Save($picture, [Drawing.Imaging.ImageFormat]::Jpeg) } finally { $bitmap.Dispose() }
    } '设计图格式与扩展名不符'
    Run-Case 'missing-row' { Write-FixtureText $manifest "$header`n" } '主图缺少清单登记'
    Run-Case 'bad-hash' { Write-FixtureText $manifest "$header`n$($row.Replace((Get-FileHash $picture).Hash,'invalid'))`n" } '图清单哈希、字节数或尺寸不符'
    Run-Case 'bad-size' { Write-FixtureText $manifest "$header`n$($row -replace '3$', '4')`n" } '图清单哈希、字节数或尺寸不符'
    Run-Case 'missing-output' {} '发布物缺失或为空' -RequireOutputs
    Run-Case 'present-output' {
        [void][IO.Directory]::CreateDirectory((Join-Path $fixture 'dist'))
        Write-FixtureText 'dist/demo.exe' 'artifact'
    } -RequireOutputs
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
} finally {
    # 仅清理本次调用创建的随机测试根目录。
    $expectedSuite = [IO.Path]::Combine($tempDirectory, $runName)
    if ([IO.Path]::GetFullPath($suite) -ceq $expectedSuite -and [IO.Directory]::Exists($expectedSuite)) {
        [IO.Directory]::Delete($expectedSuite, $true)
    }
}
