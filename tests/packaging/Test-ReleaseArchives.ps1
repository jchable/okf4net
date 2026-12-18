# SPDX-License-Identifier: LGPL-3.0-or-later
#requires -Version 7
[CmdletBinding(DefaultParameterSetName = 'StandIn')]
param(
    [Parameter(Mandatory)][string]$Rid,
    [Parameter(Mandatory, ParameterSetName = 'Published')][string]$ArchiveDir,
    [Parameter(Mandatory, ParameterSetName = 'Published')][string]$Version
)
$ErrorActionPreference = 'Stop'

$archiveScript = Join-Path $PSScriptRoot '../../packaging/New-ReleaseArchive.ps1'
$runtimeSourceDir = Join-Path $PSScriptRoot '../../packaging/licenses'
$versionDeclaration = '^\$RuntimePackVersion = ''(\d+\.\d+\.\d+)''\s*$'
$declaration = @(Select-String -LiteralPath $archiveScript -Pattern $versionDeclaration -CaseSensitive)
if ($declaration.Count -ne 1) {
    throw 'Declare one $RuntimePackVersion = ''major.minor.patch'' in New-ReleaseArchive.ps1.'
}
$runtimePackVersion = $declaration[0].Matches[0].Groups[1].Value
$runtimeTexts = @("dotnet-runtime-$runtimePackVersion-LICENSE.txt",
                  "dotnet-runtime-$runtimePackVersion-THIRD-PARTY-NOTICES.txt")
$sourceNames = @(Get-ChildItem -LiteralPath $runtimeSourceDir -File -Filter 'dotnet-runtime-*.txt' | ForEach-Object Name)
if (Compare-Object -CaseSensitive -ReferenceObject $runtimeTexts -DifferenceObject $sourceNames) {
    throw "packaging/licenses must match `$RuntimePackVersion ($runtimePackVersion). Expected [$($runtimeTexts -join ', ')]; found [$($sourceNames -join ', ')]. Refresh both texts from the runtime pack and update the constant together."
}

$isWindowsRid = $Rid.StartsWith('win-')
$extension = if ($isWindowsRid) { 'zip' } else { 'tar.gz' }
$exe = if ($isWindowsRid) { '.exe' } else { '' }
$common = @('NOTICE', 'LICENSE', 'LICENSE.GPL-3.0') + @($runtimeTexts | ForEach-Object { "licenses/$_" })
$expected = @{
    'okf'        = @("okf$exe") + $common
    'okf-render' = @("okf-render$exe") + $common + @(
        'licenses/OFL-Inter.txt', 'licenses/OFL-InterTight.txt', 'licenses/OFL-SpaceMono.txt',
        'licenses/marked-LICENSE.md')
}

function Get-ArchiveEntries([string]$Archive) {
    if ($isWindowsRid) {
        $zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path $Archive).Path)
        try { $names = @($zip.Entries | ForEach-Object FullName) } finally { $zip.Dispose() }
    } else {
        $names = @(tar tzf $Archive)
        if ($LASTEXITCODE -ne 0) { throw "tar list failed for $Archive" }
    }
    # Directory entries hold no file; a zip may spell its separator "\".
    $names | ForEach-Object { $_ -replace '\\', '/' } | Where-Object { -not $_.EndsWith('/') }
}

$standIn = $PSCmdlet.ParameterSetName -eq 'StandIn'
$work = [System.IO.Directory]::CreateTempSubdirectory('okf-archive-test-').FullName
try {
    if ($standIn) {
        $ArchiveDir = Join-Path $work 'dist'
        $Version = '0.0.0-test'
    }

    foreach ($bin in 'okf', 'okf-render') {
        if ($standIn) {
            $binary = Join-Path $work "$bin$exe"
            Set-Content -LiteralPath $binary -Value 'stand-in binary'
            if (-not $isWindowsRid) {
                [System.IO.File]::SetUnixFileMode($binary, [System.IO.UnixFileMode]'UserRead, UserWrite, UserExecute')
            }
            $archiveArgs = @{ Bin = $binary; BinName = $bin; Rid = $Rid; Version = $Version; OutDir = $ArchiveDir }
            $wrongVersion = '0.0.0'
            try {
                & $archiveScript @archiveArgs -ResolvedRuntimePackVersion @($runtimePackVersion, $wrongVersion) | Out-Null
                throw 'Archiving accepted a mismatching resolved runtime pack version.'
            } catch {
                if ($_.Exception.Message -notlike "*$wrongVersion*$runtimePackVersion*packaging/README.md*") { throw }
            }
            & $archiveScript @archiveArgs -ResolvedRuntimePackVersion $runtimePackVersion | Out-Null
        }

        $archive = Join-Path $ArchiveDir "$bin-$Version-$Rid.$extension"
        if (-not (Test-Path $archive -PathType Leaf)) { throw "archive not found: $archive" }
        if ((Get-Item $archive).Length -eq 0) { throw "archive is empty: $archive" }
        if (-not (Test-Path "$archive.sha256" -PathType Leaf)) { throw "sha256 sidecar not found: $archive.sha256" }

        $entries = @(Get-ArchiveEntries $archive)
        $diff = Compare-Object -CaseSensitive -ReferenceObject $expected[$bin] -DifferenceObject $entries
        if ($diff) {
            $missing = @($diff | Where-Object SideIndicator -eq '<=' | ForEach-Object InputObject)
            $extra = @($diff | Where-Object SideIndicator -eq '=>' | ForEach-Object InputObject)
            throw "$archive does not hold exactly its declared files -- missing: [$($missing -join ', ')]; unexpected: [$($extra -join ', ')]"
        }
        Write-Host "OK: $archive holds $($entries -join ', ')"

        $extractDir = New-Item -ItemType Directory -Path (Join-Path $work "extract-$bin")
        if ($isWindowsRid) {
            [System.IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $archive).Path, $extractDir.FullName)
        } else {
            tar xzf $archive -C $extractDir.FullName
            if ($LASTEXITCODE -ne 0) { throw "tar extract failed for $archive" }
            $mode = [System.IO.File]::GetUnixFileMode((Join-Path $extractDir.FullName $bin))
            if (($mode -band [System.IO.UnixFileMode]::UserExecute) -eq 0) {
                throw "$bin extracted from $archive is not executable (mode: $mode)"
            }
            Write-Host "OK: $bin extracted from $archive is executable ($mode)"
        }
        foreach ($file in $runtimeTexts) {
            $source = Get-FileHash -LiteralPath (Join-Path $runtimeSourceDir $file)
            $extracted = Get-FileHash -LiteralPath (Join-Path $extractDir.FullName "licenses/$file")
            if ($extracted.Hash -ne $source.Hash) { throw "$archive does not carry $file byte for byte." }
        }
    }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
