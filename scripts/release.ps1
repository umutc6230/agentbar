# Builds every release file locally, the same way the CI release job does, so a release does not depend on
# GitHub Actions. Without -Publish it only builds into dist\ and prints the checksums.
#
#   pwsh scripts/release.ps1                      # build dist\ only
#   pwsh scripts/release.ps1 -Tag v0.2.0 -Publish # build, then create the GitHub release with gh
param(
    [string]$Tag,
    [switch]$Publish
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if ($Publish -and -not $Tag) { throw "-Publish needs -Tag (for example -Tag v0.2.0)." }

dotnet build -c Release
if ($LASTEXITCODE -ne 0) { throw "build failed" }
dotnet test -c Release --no-build
if ($LASTEXITCODE -ne 0) { throw "tests failed: nothing published" }

Remove-Item -Recurse -Force dist, out -ErrorAction SilentlyContinue
New-Item -ItemType Directory dist | Out-Null

function Publish-One([string]$project, [string]$rid, [bool]$selfContained, [string]$outDir) {
    $a = @("publish", $project, "-c", "Release", "-r", $rid, "--self-contained", $selfContained.ToString().ToLower(),
        "-p:PublishSingleFile=true", "-p:DebugType=none", "-o", $outDir)
    if ($selfContained) { $a += @("-p:EnableCompressionInSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true") }
    dotnet @a
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $project $rid" }
}

# Windows WPF: framework-dependent + standalone
Publish-One "src/AgentBar" "win-x64" $false "out/win-fd"
Publish-One "src/AgentBar" "win-x64" $true "out/win-sc"
Copy-Item out/win-fd/AgentBar.exe dist/AgentBar-win-x64.exe
Copy-Item out/win-sc/AgentBar.exe dist/AgentBar-win-x64-standalone.exe

# Linux & macOS Avalonia tray app + CLI
foreach ($rid in @("linux-x64", "linux-arm64", "osx-x64", "osx-arm64")) {
    Publish-One "src/AgentBar.Desktop" $rid $true "out/$rid"
    Copy-Item "out/$rid/agentbar" "dist/agentbar-$rid"
}

# LF line endings: install.sh reads this file on Linux and macOS
$sums = Get-ChildItem dist/* | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_ -Algorithm SHA256).Hash.ToLower(), $_.Name }
[System.IO.File]::WriteAllText((Join-Path $root "dist/SHA256SUMS.txt"), ($sums -join "`n") + "`n")
Get-Content dist/SHA256SUMS.txt

if ($Publish) {
    gh release create $Tag (Get-ChildItem dist/*).FullName --title "AgentBar $Tag" `
        --notes "Windows, Linux, and macOS single-file releases. See README for install and security notes."
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
}
