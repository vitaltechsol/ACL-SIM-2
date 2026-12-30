# Builds the zip of a release: bin\package\ACL-SIM-<version>.zip, with the Release build in a folder ACL-SIM-2.
# The version is <Version> in ACL-SIM-2.csproj. Run it with "make release" on master, after merging and pulling.
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot
$out = Join-Path $repo 'bin\package'
$app = Join-Path $out 'ACL-SIM-2'

# A new folder each time, not bin\Release: that keeps files of older builds, and the SimConnect.cfg of this PC.
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet build (Join-Path $repo 'ACL-SIM-2.csproj') --configuration Release --output $app
if ($LASTEXITCODE -ne 0) { Write-Host 'The build failed: no zip made.' -ForegroundColor Red; exit 1 }

# From the built app, as "Check for updates" compares it with the release's tag.
$built = [version](Get-Item (Join-Path $app 'ACL-SIM-2.dll')).VersionInfo.FileVersion
$version = '{0}.{1}.{2}' -f $built.Major, $built.Minor, $built.Build
$zip = Join-Path $out "ACL-SIM-$version.zip"

# Windows' own tar: Compress-Archive of PowerShell 5.1 writes paths with backslashes.
& "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $out 'ACL-SIM-2'
if ($LASTEXITCODE -ne 0) { Write-Host 'The zip could not be made.' -ForegroundColor Red; exit 1 }

# Not errors: a zip to try out is fine from anywhere, one to publish is not.
$warnings = @()
git -C $repo fetch --quiet --tags origin
if ($LASTEXITCODE -ne 0) { $warnings += 'GitHub could not be reached: not checked against master.' }
if (git -C $repo status --porcelain) { $warnings += 'There are changes that are not committed.' }
if ((git -C $repo rev-parse HEAD) -ne (git -C $repo rev-parse origin/master)) { $warnings += 'This is not the latest master (git switch master, git pull).' }
if (git -C $repo tag --list "v$version") { $warnings += "v$version already exists: raise <Version> in ACL-SIM-2.csproj." }

Write-Host "`nMade $zip" -ForegroundColor Green
if ($warnings) {
    Write-Host 'Do not publish it yet:' -ForegroundColor Yellow
    $warnings | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
} else {
    Write-Host "Attach it to a new GitHub release with the tag v$version."
}
exit 0
