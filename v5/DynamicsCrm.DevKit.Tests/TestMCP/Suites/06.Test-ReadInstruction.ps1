param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "06" "read_instruction (exact H2 sections, required name + section, schema resources)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-06"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "06.01" "Single section by docs:// URI returns exactly that section" {
        $s = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide"; section = "bulk_upsert" }, 30)) "bulk_upsert"
        if ($s.kind -ne "instruction" -or $s.mode -ne "section") { throw "Expected kind=instruction mode=section, got kind=$($s.kind) mode=$($s.mode)" }
        if ((@($s.matchedSections) -join ",") -ne "bulk_upsert") { throw "Expected matchedSections=[bulk_upsert], got [$(@($s.matchedSections) -join ',')]" }
        if (-not $s.content.StartsWith('## `bulk_upsert`')) { throw "Content does not start with the requested H2 heading" }
        foreach ($legacy in @("instructions", "schemas", "sections", "referencedBy", "toc")) {
            if (@($s.PSObject.Properties.Name) -contains $legacy) { throw "Structured result must not expose legacy field '$legacy'" }
        }
        return "mode=$($s.mode) lines=$($s.lines)/$($s.totalLines)"
    }

    Invoke-LiveCase "06.02" "Multiple sections: space, comma, and semicolon separators keep requested order" {
        $s = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide"; section = "bulk_delete_job, bulk_upsert; bulk_delete" }, 30)) "multi"
        $m = @($s.matchedSections) -join ","
        if ($m -ne "bulk_delete_job,bulk_upsert,bulk_delete") { throw "Expected bulk_delete_job,bulk_upsert,bulk_delete, got $m" }
        return "matched=$m lines=$($s.lines)"
    }

    Invoke-LiveCase "06.03" "Bare guide name, different casing, and trailing slash resolve to the same guide" {
        $s = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "DATA_OPERATIONS_GUIDE/"; section = "bulk_upsert" }, 30)) "bare name"
        if ($s.name -ne "data_operations_guide" -or $s.uri -ne "docs://data_operations_guide") { throw "Expected the canonical guide name/uri, got name=$($s.name) uri=$($s.uri)" }
        return "resolved $($s.uri)"
    }

    Invoke-LiveCase "06.04" "Sweep 100% of the sections advertised in tools/list descriptions" {
        $tools = @($session.SendRequest("tools/list", @{}, 30).tools)
        $pattern = '^- (docs://[a-z0-9_]+) \| sections:\s*(.+)$'
        $groups = 0
        $indexedTools = 0
        $unique = [System.Collections.Generic.HashSet[string]]::new()
        foreach ($tool in $tools) {
            if ($tool.name -eq "read_instruction" -or [string]::IsNullOrWhiteSpace($tool.description)) { continue }
            $lines = @($tool.description -split "`n" | Where-Object { $_ -match $pattern })
            if ($lines.Count -eq 0) { continue }
            $indexedTools++
            foreach ($line in $lines) {
                $null = $line -match $pattern
                $guide = $Matches[1]
                foreach ($group in ($Matches[2] -split ';')) {
                    if ([string]::IsNullOrWhiteSpace($group)) { continue }
                    $part = $group.Trim()
                    $eq = $part.IndexOf('=')
                    if ($eq -gt 0) { $part = $part.Substring($eq + 1).Trim() }
                    $res = $session.SendRequest("tools/call", @{ name = "read_instruction"; arguments = @{ name = $guide; section = $part } }, 30)
                    if ($res.isError -eq $true) {
                        $txt = ($res.content | ForEach-Object { $_.text }) -join " "
                        throw "$($tool.name) advertises '$guide' section '$part' which failed: $txt"
                    }
                    $groups++
                    foreach ($k in ($part -split ',')) { $null = $unique.Add($guide + "|" + $k.Trim()) }
                }
            }
        }
        if ($unique.Count -lt 100) { throw "Expected >= 100 advertised sections, swept $($unique.Count)" }
        return "$groups/$groups advertised section groups readable on $indexedTools tools ($($unique.Count) unique sections)"
    }

    Invoke-LiveCase "06.05" "XML schemas are MCP resources (resources/read); read_instruction redirects to them" {
        $uris = @($session.SendRequest("resources/list", @{}, 30).resources | ForEach-Object { $_.uri } | Sort-Object)
        $expected = @("schema://fetchxml", "schema://formxml", "schema://layoutxml", "schema://sitemapxml")
        if (($uris -join ",") -ne ($expected -join ",")) { throw "Expected only the 4 schema:// resources, got: $($uris -join ', ')" }
        $xml = $session.SendRequest("resources/read", @{ uri = "schema://formxml" }, 30)
        if (-not $xml.contents -or [string]::IsNullOrWhiteSpace($xml.contents[0].text)) { throw "resources/read schema://formxml returned no text" }
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "schema://formxml"; section = "table" }, 30)) "schema name" "schema_use_resource"
        $rejected = $false
        try { $null = $session.SendRequest("resources/read", @{ uri = "docs://data_operations_guide" }, 30) }
        catch { $rejected = $_.Exception.Message -like "*Unknown resource URI*" }
        if (-not $rejected) { throw "resources/read docs://data_operations_guide must be rejected (guides are not resources)" }
        return "resources=$($uris -join ',') | formxml schema $($xml.contents[0].text.Length) chars"
    }

    Invoke-LiveCase "06.06" "Negative: name and section are both required (no catalog or full-guide mode)" {
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{}, 30)) "empty" "section_required"
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide" }, 30)) "name only" "section_required"
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide"; section = "   " }, 30)) "blank section" "section_required"
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ section = "bulk_upsert" }, 30)) "section only" "name_required"
        return "Both required; no catalog and no full-guide read"
    }

    Invoke-LiveCase "06.07" "Negative: reserved words and malformed keys are rejected before any lookup" {
        foreach ($bad in @("all", "toc", "TOC", "null", "Bulk_Upsert", "bulk-upsert", "bulk__upsert")) {
            $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide"; section = $bad }, 30)) "key $bad" "invalid_section_key"
        }
        return "all, toc, TOC, null, Bulk_Upsert, bulk-upsert, bulk__upsert -> invalid_section_key"
    }

    Invoke-LiveCase "06.08" "Negative: one missing key fails the whole call and leaks no content" {
        $txt = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide"; section = "bulk_upsert, no_such_key" }, 30)) "mixed" "section_not_found"
        if ($txt -like "*5,000*") { throw "Valid section content leaked although another key was missing" }
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "docs://data_operations_guide"; section = "upsert" }, 30)) "substring" "section_not_found"
        return "All-or-nothing; no TOC or content in the error"
    }

    Invoke-LiveCase "06.09" "Negative: unknown guide and unknown schema URI return distinct error codes" {
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "docs://does_not_exist_xyz"; section = "bulk_upsert" }, 30)) "unknown guide" "guide_not_found"
        $txt = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "schema://unknown"; section = "table" }, 30)) "unknown schema" "schema_not_found"
        if ($txt -notlike "*schema://formxml*") { throw "schema_not_found must list the known schema URIs" }
        return "guide_not_found | schema_not_found (lists known schema URIs)"
    }

    Invoke-LiveCase "06.10" "Negative: non-string JSON arguments return the 3-part error, not an SDK binding error" {
        $cases = @(
            @{ label = "section array";  args = @{ name = "docs://data_operations_guide"; section = @("bulk_upsert") }; param = "section" },
            @{ label = "section number"; args = @{ name = "docs://data_operations_guide"; section = 5 }; param = "section" },
            @{ label = "section object"; args = @{ name = "docs://data_operations_guide"; section = @{ key = "bulk_upsert" } }; param = "section" },
            @{ label = "name array";     args = @{ name = @("docs://data_operations_guide"); section = "bulk_upsert" }; param = "name" }
        )
        foreach ($c in $cases) {
            $txt = Assert-ToolErr ($session.CallTool("read_instruction", $c.args, 30)) $c.label "invalid_argument_type"
            if ($txt -notlike "*Parameter '$($c.param)' must be a JSON string.*") { throw "$($c.label): unexpected error text: $txt" }
            if ($txt -like "*An error occurred invoking*") { throw "$($c.label): SDK binding error leaked instead of the tool error" }
        }
        return "array/number/object -> invalid_argument_type with [Error]/[Hint]/[Detail]"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
