# Normalize line endings of all .txt files under a directory to CRLF.
# Why: Rain World's InGameTranslator.LoadShortStrings parses strings.txt with
# Regex.Split(text, "\r\n"). If line endings are LF-only, the whole file is
# treated as a single line and only the first key registers; every other
# translation silently falls back to the English key (menu shows English,
# combo items get truncated with dots). This script runs after the
# BuildModFolder copy in dotnet build so the deployed .txt files are always
# CRLF regardless of the source files' line endings.
param(
    [Parameter(Mandatory = $true)]
    [string]$Dir
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $Dir)) {
    Write-Host "NormalizeTextEol: directory not found, skipped: $Dir"
    exit 0
}

$count = 0
Get-ChildItem -LiteralPath $Dir -Recurse -Filter *.txt | ForEach-Object {
    $path = $_.FullName
    $text = [System.IO.File]::ReadAllText($path)
    # Normalize to LF first, then convert everything to CRLF.
    # Already-CRLF files come out unchanged and are skipped.
    $normalized = ($text -replace "`r`n", "`n") -replace "`n", "`r`n"
    if ($normalized -ne $text) {
        [System.IO.File]::WriteAllText($path, $normalized)
        $count++
    }
}

Write-Host "NormalizeTextEol: normalized $count file(s) under $Dir"
