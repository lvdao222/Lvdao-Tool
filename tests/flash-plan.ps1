param(
    [string]$Image = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Image)) {
    $settings = Join-Path $env:LOCALAPPDATA 'LvdaoToolBox\settings.json'
    if (Test-Path -LiteralPath $settings) {
        $out = (Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).OutputDirectory
        if ($out) {
            $candidate = Get-ChildItem -LiteralPath $out -Filter 'boot-*.img' -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if ($candidate) { $Image = $candidate.FullName }
        }
    }
}

if (-not (Test-Path -LiteralPath $Image)) {
    Write-Output "skip: image not found: $Image"
    exit 0
}

$name = [IO.Path]::GetFileNameWithoutExtension($Image)
if ($name -match '_([ab])$') {
    $name = $name.Substring(0, $name.Length - 2)
}
$name = $name -replace '[-_]\d{8}[-_]\d{4,6}$', ''
$name = $name -replace '[-_]\d{10,14}$', ''

$target = "${name}_a"
if ($target -ne 'boot_a') {
    throw "expected boot_a, got $target"
}

Write-Output "ok: $name -> $target"
