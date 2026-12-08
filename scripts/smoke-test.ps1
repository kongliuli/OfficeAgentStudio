[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://localhost:5080',
    [string]$WorkspaceId = 'studio-main',
    [string]$BranchId = 'main',
    [string]$DocumentId = 'fin-model-01',
    [string]$SheetName = 'Sales'
)

$ErrorActionPreference = 'Stop'

function Invoke-JsonPost {
    param(
        [string]$Uri,
        [hashtable]$Headers = @{},
        [object]$Body = @{}
    )

    $json = $Body | ConvertTo-Json -Depth 10 -Compress
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
    return Invoke-RestMethod `
        -Method Post `
        -Uri $Uri `
        -Headers $Headers `
        -ContentType 'application/json; charset=utf-8' `
        -Body $bytes
}

function Invoke-McpTool {
    param(
        [string]$ToolName,
        [hashtable]$Arguments
    )

    $headers = @{
        'Mcp-Method'           = 'tools/call'
        'Mcp-Name'             = $ToolName
        'Mcp-Protocol-Version' = '2026-07-28'
    }

    $resp = Invoke-JsonPost -Uri "$BaseUrl/mcp" -Headers $headers -Body @{ arguments = $Arguments }
    if ($resp.isError) {
        $errText = ($resp.content | ForEach-Object { $_.text }) -join '; '
        throw "MCP tool '$ToolName' returned error: $errText"
    }
    return $resp.structuredContent
}

function Assert-Condition {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) {
        throw "ASSERTION FAILED: $Message"
    }
}

Write-Host "`n[1/6] MCP 2026-07-28 server/discover" -ForegroundColor Cyan
$discover = Invoke-JsonPost `
    -Uri "$BaseUrl/mcp" `
    -Headers @{ 'Mcp-Method' = 'server/discover'; 'Mcp-Protocol-Version' = '2026-07-28' } `
    -Body @{}

Assert-Condition ($discover.protocolVersion -eq '2026-07-28') "Expected protocolVersion 2026-07-28, got $($discover.protocolVersion)"
Write-Host "  OK -> $($discover.serverInfo.name) v$($discover.serverInfo.version) ($($discover.protocolVersion))" -ForegroundColor Green

Write-Host "`n[2/6] Write baseline formula (Sales!E2 = '=C2-B2')" -ForegroundColor Cyan
$baseline = Invoke-McpTool -ToolName 'excel_apply_edits' -Arguments @{
    workspace_id   = $WorkspaceId
    branch_id      = $BranchId
    document_id    = $DocumentId
    sheet_name     = $SheetName
    commit_message = 'Baseline: add Delta column'
    edits          = @(
        @{ a1 = 'E1'; value = 'Delta' },
        @{ a1 = 'E2'; formula = '=C2-B2' }
    )
}

Assert-Condition ($baseline.status -eq 'ok') "Expected baseline status 'ok', got '$($baseline.status)'"
Assert-Condition ($baseline.evaluated_values.E2 -eq 360) "Expected E2=360, got $($baseline.evaluated_values.E2)"
Assert-Condition (-not [string]::IsNullOrWhiteSpace($baseline.commit_id)) 'Baseline commit_id missing'
$baselineCommitId = $baseline.commit_id
Write-Host "  OK -> E2=$($baseline.evaluated_values.E2), commit_id=$baselineCommitId" -ForegroundColor Green

Write-Host "`n[3/6] Inject intentional formula error (Sales!E2 = '=C2/0')" -ForegroundColor Cyan
$broken = Invoke-McpTool -ToolName 'excel_apply_edits' -Arguments @{
    workspace_id   = $WorkspaceId
    branch_id      = $BranchId
    document_id    = $DocumentId
    sheet_name     = $SheetName
    commit_message = 'Intentional broken formula (#DIV/0!)'
    edits          = @(
        @{ a1 = 'E2'; formula = '=C2/0' }
    )
}

Assert-Condition ($broken.status -eq 'formula_error') "Expected status 'formula_error', got '$($broken.status)'"
Assert-Condition ($broken.diagnostics.Count -ge 1) 'Expected at least 1 diagnostic entry'
Assert-Condition ($broken.diagnostics[0].error_code -eq '#DIV/0!') "Expected #DIV/0!, got $($broken.diagnostics[0].error_code)"
$brokenCommitId = $broken.commit_id
Write-Host "  OK -> Caught $($broken.diagnostics[0].error_code) @ $($broken.diagnostics[0].a1), commit_id=$brokenCommitId" -ForegroundColor Yellow
Write-Host "  Hint -> $($broken.repair_hint)" -ForegroundColor DarkYellow

Write-Host "`n[4/6] Self-healing repair driven by diagnostics (Sales!E2 = '=(C2-B2)/B2')" -ForegroundColor Cyan
$targetCell = $broken.diagnostics[0].a1
$healed = Invoke-McpTool -ToolName 'excel_apply_edits' -Arguments @{
    workspace_id   = $WorkspaceId
    branch_id      = $BranchId
    document_id    = $DocumentId
    sheet_name     = $SheetName
    commit_message = "Self-heal $targetCell after $($broken.diagnostics[0].error_code)"
    edits          = @(
        @{ a1 = $targetCell; formula = '=(C2-B2)/B2' }
    )
}

Assert-Condition ($healed.status -eq 'ok') "Expected healed status 'ok', got '$($healed.status)'"
Assert-Condition ($healed.diagnostics.Count -eq 0) "Expected 0 diagnostics after repair, got $($healed.diagnostics.Count)"
Assert-Condition ([math]::Abs([double]$healed.evaluated_values.E2 - 0.3) -lt 0.0001) "Expected E2~=0.3, got $($healed.evaluated_values.E2)"
$healedCommitId = $healed.commit_id
Write-Host "  OK -> Repaired E2=$($healed.evaluated_values.E2), commit_id=$healedCommitId" -ForegroundColor Green

Write-Host "`n[5/6] Inspect SQLite Office-Git DAG (/api/git/graph)" -ForegroundColor Cyan
$graph = Invoke-RestMethod -Method Get -Uri "$BaseUrl/api/git/graph?workspaceId=$WorkspaceId&documentId=$DocumentId&limit=10"
$commitIds = @($graph.commits | ForEach-Object { $_.commitId })
Assert-Condition ($commitIds -contains $baselineCommitId) "Baseline commit $baselineCommitId missing in graph"
Assert-Condition ($commitIds -contains $brokenCommitId) "Broken commit $brokenCommitId missing in graph"
Assert-Condition ($commitIds -contains $healedCommitId) "Healed commit $healedCommitId missing in graph"
Write-Host "  OK -> Graph contains $($graph.commits.Count) commits, active branches: $(($graph.branches | ForEach-Object { "$($_.branchId)@$($_.headCommitId)" }) -join ', ')" -ForegroundColor Green

Write-Host "`n[6/6] Rollback to baseline commit $baselineCommitId (/api/git/rollback)" -ForegroundColor Cyan
$rollback = Invoke-JsonPost -Uri "$BaseUrl/api/git/rollback" -Body @{
    workspaceId    = $WorkspaceId
    branchId       = $BranchId
    targetCommitId = $baselineCommitId
}

Assert-Condition ($rollback.commitId -eq $baselineCommitId) "Rollback target mismatch: $($rollback.commitId)"
Assert-Condition ($rollback.canvasSynced -eq $true) "Canvas did not sync rollback: $($rollback.canvasError)"

$verifyRead = Invoke-McpTool -ToolName 'excel_read_range' -Arguments @{
    workspace_id     = $WorkspaceId
    branch_id        = $BranchId
    document_id      = $DocumentId
    sheet_name       = $SheetName
    range_a1         = 'E2'
    include_formulas = $true
}

$e2Cell = $verifyRead.cells | Where-Object { $_.a1 -eq 'E2' } | Select-Object -First 1
Assert-Condition ($null -ne $e2Cell) 'Cell E2 missing after rollback'
Assert-Condition ($e2Cell.value -eq 360) "Expected E2=360 after rollback, got $($e2Cell.value)"
Assert-Condition ($e2Cell.formula -eq '=C2-B2') "Expected formula '=C2-B2' after rollback, got $($e2Cell.formula)"

Write-Host "  OK -> Rolled back in-place (deltasReplayed=$($rollback.deltasReplayed)), E2=$($e2Cell.value), formula=$($e2Cell.formula)" -ForegroundColor Green
Write-Host "`nALL 6 END-TO-END CHECKS PASSED." -ForegroundColor Green
