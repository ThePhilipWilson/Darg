# WOR-0609: the forced-LSP trials (the agent is told to use the LSP tool), 3 cards x 2 reps.
foreach ($r in 1, 2) { foreach ($c in 'A', 'B', 'C') {
    "== $c force $r $(Get-Date -f T)"
    pwsh -NoProfile -File (Join-Path $PSScriptRoot 'lsp-trial.ps1') -Card $c -Mode force -Rep $r 2>&1 | Select-Object -Last 25
} }
"== all done $(Get-Date -f T)"
