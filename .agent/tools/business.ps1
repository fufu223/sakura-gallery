<#
.SYNOPSIS
读取上一级 BUSINESS.md，无参数时输出首个业务标题之前的索引。
.PARAMETER Id
按业务 ID 读取一个章节，包含二级标题。输入忽略大小写，文档使用大写 ASCII 字母和连字符。
.PARAMETER Check
校验索引登记、章节标题、锚点及相对文件链接。相对路径以文档所在目录为基准。
索引和每节各限 40 行、4096 个 UTF-8 字节，包含标题及原始换行符。文件开头的 BOM 不计入。
.NOTES
成功退出 0。文档无效、读取失败或指定的 ID 无效或不存在时返回非零。
#>
[CmdletBinding(DefaultParameterSetName = 'Read')]
param(
    [Parameter(ParameterSetName = 'Read')][ValidateNotNullOrEmpty()][string] $Id,
    [Parameter(ParameterSetName = 'Check', Mandatory)][switch] $Check
)

$ErrorActionPreference = 'Stop'
try {
    $idPattern = 'BIZ-[A-Z]+(?:-[A-Z]+)*'
    $wanted = ''
    if ($PSBoundParameters.ContainsKey('Id')) {
        $wanted = $Id.ToUpperInvariant()
        if ($Id -cmatch '[^\x00-\x7F]' -or $wanted -cnotmatch "^$idPattern\z") {
            throw "非法业务 ID：$Id"
        }
    }

    $directory = Split-Path -Parent $PSScriptRoot
    $path = Join-Path $directory 'BUSINESS.md'
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $text = $utf8.GetString([IO.File]::ReadAllBytes($path))
    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }
    $sections = @{}
    $entries = @{}
    $references = @{}  # 记录正文关联的行号，读到 EOF 后再校验，以支持前向引用。
    $section = ''  # 空 ID 表示首个业务标题之前的索引。
    $found = ($wanted -eq '')
    $fence = ''
    $lineNo = $lineCount = $byteCount = 0

    # 保留每行原始换行符以计量字节；末尾的单个换行不会额外生成一行。
    foreach ($physicalLine in [regex]::Matches($text, '[^\r\n]*(?:\r\n|[\r\n])|[^\r\n]+\z')) {
        $lineNo++
        $line = $physicalLine.Value.TrimEnd("`r", "`n")
        $markup = ($fence -eq '')
        if ($line -cmatch '^ {0,3}(`{3,}|~{3,})(.*)\z') {
            $marker = $Matches[1]
            if ($fence -eq '') { $fence = $marker }
            elseif ($marker.StartsWith($fence) -and $Matches[2].Trim() -eq '') { $fence = '' }
            $markup = $false
        }

        if ($markup -and $line -cmatch "^## ($idPattern)\z") {
            if (!$Check -and $section -ceq $wanted) { break }
            $section = $Matches[1]
            $lineCount = $byteCount = 0
            if ($Check) {
                if ($sections.ContainsKey($section)) { throw "第 $lineNo 行重复章节：$section" }
                $sections[$section] = $true
            }
        }
        if (!$Check) {
            if ($section -ceq $wanted) {
                $found = $true
                $line
            }
            continue
        }

        $lineCount++
        $byteCount += $utf8.GetByteCount($physicalLine.Value)
        if ($lineCount -gt 40 -or $byteCount -gt 4096) {
            $name = if ($section) { $section } else { '索引' }
            throw "第 $lineNo 行，$name 已达 $lineCount 行、$byteCount 字节（上限 40 行、4096 字节）。"
        }
        if (!$markup) { continue }
        if ($line -cmatch '^ {0,3}##(?:[ \t]|\z)' -and $line -cnotmatch "^## $idPattern\z") {
            throw "第 $lineNo 行的二级标题应为 ## BIZ-ID：$line"
        }

        # 跳过行内代码示例；文件链接只查询目标是否存在，不读取或遍历源码。
        $prose = $line -replace '(?<!`)(`+)(?!`).*?(?<!`)\1(?!`)', ''
        $rowEntry = $false
        foreach ($link in [regex]::Matches($prose, '\[([^\[\]]*)\](?:\(([^()]*)\))?')) {
            $label = $link.Groups[1].Value
            $target = $link.Groups[2].Value
            if ($label -match '^BIZ-' -or $target -match '^#biz-') {
                if ($label -cnotmatch "^$idPattern\z" -or $target -cne ('#' + $label.ToLowerInvariant())) {
                    throw "第 $lineNo 行的业务 ID 或锚点不正确：$($link.Value)"
                }
                if ($section) {
                    $references[$label] = $lineNo
                } else {
                    if ($rowEntry) { throw "第 $lineNo 行只能登记一个业务 ID。" }
                    if ($entries.ContainsKey($label)) { throw "第 $lineNo 行重复登记：$label" }
                    $entries[$label] = $true
                    $rowEntry = $true
                }
            } elseif ($target.StartsWith('../') -and ![IO.File]::Exists((Join-Path $directory $target))) {
                throw "第 $lineNo 行的链接目标不存在：$target"
            }
        }
    }

    if ($Check) {
        if (!$sections.Count) { throw '文档没有业务章节。' }
        foreach ($key in $entries.Keys) {
            if (!$sections.ContainsKey($key)) { throw "索引登记没有对应章节：$key" }
        }
        foreach ($key in $sections.Keys) {
            if (!$entries.ContainsKey($key)) { throw "章节缺少索引登记：$key" }
        }
        foreach ($key in $references.Keys) {
            if (!$sections.ContainsKey($key)) { throw "第 $($references[$key]) 行关联了不存在的章节：$key" }
        }
        "校验通过，共 $($sections.Count) 个业务章节。"
    } elseif (!$found) {
        throw "未找到业务章节：$Id"
    }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
