# 从设置页 XAML 生成设置搜索静态索引。
# 修改设置卡片标题 / ComboBoxItem 文案后，在仓库根目录运行：
#   powershell -ExecutionPolicy Bypass -File build\generate-settings-search-catalog.ps1
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'

$viewsRoot = Join-Path $RepoRoot 'Ink Canvas\Windows\SettingsViews'
$outputFile = Join-Path $viewsRoot 'SettingsSearchCatalog.g.cs'

function ConvertTo-CSharpLiteral([string]$value) {
    if ($null -eq $value) { return 'null' }
    $escaped = $value.Replace('\', '\\').Replace('"', '\"').Replace("`r", '').Replace("`n", '\n').Replace("`t", '\t')
    return '"' + $escaped + '"'
}

function Resolve-XamlText {
    param($Element, [string]$RawValue)

    $value = "$RawValue".Trim()
    if ([string]::IsNullOrEmpty($value)) { return $null }

    if ($value -match '^\{x:Static\s+([A-Za-z0-9_]+):([A-Za-z0-9_\.]+)\s*\}$') {
        $prefix = $Matches[1]
        $member = $Matches[2]
        $namespaceUri = $Element.GetNamespaceOfPrefix($prefix)
        if ($namespaceUri -like 'clr-namespace:*') {
            $clrNamespace = $namespaceUri.Substring('clr-namespace:'.Length).Split(';')[0]
            $lastDot = $member.LastIndexOf('.')
            if ($lastDot -gt 0) {
                return [pscustomobject]@{
                    Literal  = $null
                    TypeName = "$clrNamespace.$($member.Substring(0, $lastDot))"
                    Property = $member.Substring($lastDot + 1)
                }
            }
        }
        return $null
    }

    # 绑定、其它标记扩展、或占位文本不参与索引。
    if ($value.StartsWith('{') -or $value.StartsWith('<')) { return $null }

    return [pscustomobject]@{ Literal = $value; TypeName = $null; Property = $null }
}

$allEntries = New-Object System.Collections.Generic.List[object]
$seenKeys = New-Object System.Collections.Generic.HashSet[string]

$pageFiles = Get-ChildItem -Path $viewsRoot -Recurse -Filter '*.xaml' | Where-Object {
    Test-Path ($_.FullName + '.cs')
}

foreach ($xamlFile in $pageFiles) {
    $code = [System.IO.File]::ReadAllText($xamlFile.FullName + '.cs')
    $classMatch = [regex]::Match($code, 'partial\s+class\s+([A-Za-z0-9_]+)')
    if (-not $classMatch.Success) { continue }

    $namespaceMatch = [regex]::Match($code, '(?m)^\s*namespace\s+([A-Za-z0-9_\.]+)')
    $pageTypeName = if ($namespaceMatch.Success) {
        "$($namespaceMatch.Groups[1].Value).$($classMatch.Groups[1].Value)"
    } else {
        $classMatch.Groups[1].Value
    }

    try {
        [xml]$doc = [System.IO.File]::ReadAllText($xamlFile.FullName)
    } catch {
        Write-Warning "跳过无法解析的 XAML: $($xamlFile.FullName) -> $($_.Exception.Message)"
        continue
    }

    $cardStack = New-Object System.Collections.Stack

    function Visit-XamlNode($node) {
        if ($null -eq $node -or $node -isnot [System.Xml.XmlElement]) { return }

        $pushed = $false
        $localName = $node.LocalName

        if ($localName -eq 'SettingsCard' -or $localName -eq 'LabeledSettingsCard' -or $localName -eq 'SettingsExpander') {
            $header = Resolve-XamlText -Element $node -RawValue $node.GetAttribute('Header')
            if ($null -ne $header) {
                $key = if ($header.Literal) {
                    "$pageTypeName|L|$($header.Literal)"
                } else {
                    "$pageTypeName|R|$($header.TypeName)|$($header.Property)"
                }

                if ($seenKeys.Add($key)) {
                    $entry = [pscustomobject]@{
                        PageType     = $pageTypeName
                        Literal      = $header.Literal
                        TypeName     = $header.TypeName
                        Property     = $header.Property
                        Keywords     = New-Object System.Collections.Generic.List[string]
                        KeywordRefs  = New-Object System.Collections.Generic.List[object]
                    }
                    $allEntries.Add($entry)
                    $cardStack.Push($entry)
                } else {
                    $cardStack.Push($null)
                }
            } else {
                $cardStack.Push($null)
            }
            $pushed = $true
        }
        elseif ($localName -eq 'ComboBoxItem' -and $cardStack.Count -gt 0) {
            $owner = $cardStack.Peek()
            if ($null -ne $owner) {
                $content = $node.GetAttribute('Content')
                if ([string]::IsNullOrEmpty($content)) { $content = $node.InnerText }
                $resolved = Resolve-XamlText -Element $node -RawValue $content
                if ($null -ne $resolved) {
                    if ($resolved.Literal) {
                        if (-not $owner.Keywords.Contains($resolved.Literal)) {
                            $owner.Keywords.Add($resolved.Literal)
                        }
                    } else {
                        $refKey = "$($resolved.TypeName)|$($resolved.Property)"
                        if (-not ($owner.KeywordRefs | Where-Object { "$($_.TypeName)|$($_.Property)" -eq $refKey })) {
                            $owner.KeywordRefs.Add($resolved)
                        }
                    }
                }
            }
        }

        foreach ($child in $node.ChildNodes) {
            if ($child -is [System.Xml.XmlElement]) { Visit-XamlNode $child }
        }

        if ($pushed) { [void]$cardStack.Pop() }
    }

    Visit-XamlNode $doc.DocumentElement
}

$builder = New-Object System.Text.StringBuilder
[void]$builder.AppendLine('// <auto-generated>')
[void]$builder.AppendLine('// 本文件由 build/generate-settings-search-catalog.ps1 从 SettingsViews 下的 XAML 生成。')
[void]$builder.AppendLine('// 修改设置卡片标题或 ComboBoxItem 文案后请重新运行脚本，不要直接编辑本文件。')
[void]$builder.AppendLine('// </auto-generated>')
[void]$builder.AppendLine()
[void]$builder.AppendLine('using System;')
[void]$builder.AppendLine()
[void]$builder.AppendLine('namespace Ink_Canvas.Windows.SettingsViews')
[void]$builder.AppendLine('{')
[void]$builder.AppendLine('    internal static class SettingsSearchCatalog')
[void]$builder.AppendLine('    {')
[void]$builder.AppendLine('        internal sealed class Entry')
[void]$builder.AppendLine('        {')
[void]$builder.AppendLine('            internal Entry(string pageTypeName, string literalTitle, string resourceTypeName, string resourceProperty, string[] literalKeywords, KeywordRef[] keywordRefs)')
[void]$builder.AppendLine('            {')
[void]$builder.AppendLine('                PageTypeName = pageTypeName;')
[void]$builder.AppendLine('                LiteralTitle = literalTitle;')
[void]$builder.AppendLine('                ResourceTypeName = resourceTypeName;')
[void]$builder.AppendLine('                ResourceProperty = resourceProperty;')
[void]$builder.AppendLine('                LiteralKeywords = literalKeywords;')
[void]$builder.AppendLine('                KeywordRefs = keywordRefs;')
[void]$builder.AppendLine('            }')
[void]$builder.AppendLine()
[void]$builder.AppendLine('            internal string PageTypeName { get; }')
[void]$builder.AppendLine('            internal string LiteralTitle { get; }')
[void]$builder.AppendLine('            internal string ResourceTypeName { get; }')
[void]$builder.AppendLine('            internal string ResourceProperty { get; }')
[void]$builder.AppendLine('            internal string[] LiteralKeywords { get; }')
[void]$builder.AppendLine('            internal KeywordRef[] KeywordRefs { get; }')
[void]$builder.AppendLine('        }')
[void]$builder.AppendLine()
[void]$builder.AppendLine('        internal readonly struct KeywordRef')
[void]$builder.AppendLine('        {')
[void]$builder.AppendLine('            internal KeywordRef(string typeName, string property)')
[void]$builder.AppendLine('            {')
[void]$builder.AppendLine('                TypeName = typeName;')
[void]$builder.AppendLine('                Property = property;')
[void]$builder.AppendLine('            }')
[void]$builder.AppendLine()
[void]$builder.AppendLine('            internal string TypeName { get; }')
[void]$builder.AppendLine('            internal string Property { get; }')
[void]$builder.AppendLine('        }')
[void]$builder.AppendLine()
[void]$builder.AppendLine('        internal static readonly Entry[] Entries =')
[void]$builder.AppendLine('        {')

foreach ($entry in $allEntries) {
    $literalTitle = ConvertTo-CSharpLiteral $entry.Literal
    $typeName = ConvertTo-CSharpLiteral $entry.TypeName
    $property = ConvertTo-CSharpLiteral $entry.Property
    $keywords = ($entry.Keywords | ForEach-Object { ConvertTo-CSharpLiteral $_ }) -join ', '
    $keywordRefs = ($entry.KeywordRefs | ForEach-Object {
        'new KeywordRef(' + (ConvertTo-CSharpLiteral $_.TypeName) + ', ' + (ConvertTo-CSharpLiteral $_.Property) + ')'
    }) -join ', '

    [void]$builder.AppendLine("            new Entry(`"$($entry.PageType)`", $literalTitle, $typeName, $property, new string[] { $keywords }, new KeywordRef[] { $keywordRefs }),")
}

[void]$builder.AppendLine('        };')
[void]$builder.AppendLine('    }')
[void]$builder.AppendLine('}')

Set-Content -LiteralPath $outputFile -Value $builder.ToString() -Encoding UTF8
Write-Host "已生成 $outputFile，共 $($allEntries.Count) 个设置项。"
