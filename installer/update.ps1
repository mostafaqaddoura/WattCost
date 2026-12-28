# Lists every installed file with its hash, for the update check in the app and for the next releases. When there are
# lists of earlier releases, it also builds a small installer with only the files that changed since then.
param([Parameter(Mandatory)][string]$Version, [string]$Previous)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$published = Join-Path $root 'artifacts/publish'
$output = Join-Path $root 'artifacts/installer'

# Raw size. The newest earlier release is always covered, older ones only while the update stays small.
$smallEnough = 30MB

function Get-ReleaseFile([string]$Name) {
    $file = Get-Item (Join-Path $output $Name)
    [ordered]@{ Name = $file.Name; Size = $file.Length; Sha256 = (Get-FileHash $file -Algorithm SHA256).Hash }
}

$files = [ordered]@{}
$sizes = @{}
foreach ($file in Get-ChildItem $published -Recurse -File | Sort-Object FullName) {
    $path = $file.FullName.Substring((Get-Item $published).FullName.Length + 1).Replace('\', '/')
    $files[$path] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $sizes[$path] = $file.Length
}

$earlier = @(if ($Previous -and (Test-Path $Previous)) {
    Get-ChildItem $Previous -Filter 'WattCost-*-files.json' | ForEach-Object { Get-Content $_.FullName -Raw -Encoding utf8 | ConvertFrom-Json } |
        Where-Object { [version]$_.Version -lt [version]$Version } | Sort-Object { [version]$_.Version } -Descending
})
$changed = @()
foreach ($release in $earlier) {
    $more = @($files.Keys | Where-Object { $changed -contains $_ -or $release.Files.$_ -ne $files[$_] })
    $size = ($more | ForEach-Object { $sizes[$_] } | Measure-Object -Sum).Sum
    if ($changed.Count -and $size -gt $smallEnough) { break }
    $changed = $more
    "The small update covers $($release.Version): $($changed.Count) of $($files.Count) files, $([math]::Round($size / 1MB, 1)) MB before compression"
}

$setup = Get-ReleaseFile "WattCost-$Version-setup.exe"
$update = $null
if ($changed.Count) {
    $list = Join-Path $root 'artifacts/changed-files.iss'
    $lines = foreach ($path in $changed) {
        $source = $path.Replace('/', '\').Replace('{', '{{')
        "Source: `"$published\$source`"; DestDir: `"{app}\$(Split-Path $source)`"; Flags: ignoreversion"
    }
    Set-Content $list $lines -Encoding utf8
    & "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /Q "/DAppVersion=$Version" "/DChangedFiles=$list" (Join-Path $PSScriptRoot 'WattCost.iss')
    if ($LASTEXITCODE -ne 0) { throw "The small update failed ($LASTEXITCODE)" }
    $update = Get-ReleaseFile "WattCost-$Version-update.exe"
    $update.Changed = $changed
}

$manifest = [ordered]@{ Version = $Version; Setup = $setup; Update = $update; Files = $files } | ConvertTo-Json -Depth 5 -Compress
[IO.File]::WriteAllText((Join-Path $output "WattCost-$Version-files.json"), $manifest)
"Setup $([math]::Round($setup.Size / 1MB, 1)) MB, small update $(if ($update) { "$([math]::Round($update.Size / 1MB, 1)) MB" } else { 'none' })"
