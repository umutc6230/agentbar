# Builds every release file locally, the same way the CI release job does, so a release does not depend on
# GitHub Actions. Without -Publish it only builds into dist\release\ and prints the checksums.
#
#   pwsh scripts/release.ps1                      # build dist\release\ only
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

# only our own folders: dist and out also hold local files (promo videos and their sources) that git does not have
Remove-Item -Recurse -Force dist/release, out/publish -ErrorAction SilentlyContinue
New-Item -ItemType Directory dist/release | Out-Null

function Publish-One([string]$project, [string]$rid, [bool]$selfContained, [string]$outDir) {
    $a = @("publish", $project, "-c", "Release", "-r", $rid, "--self-contained", $selfContained.ToString().ToLower(),
        "-p:PublishSingleFile=true", "-p:DebugType=none", "-o", $outDir)
    if ($selfContained) { $a += @("-p:EnableCompressionInSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true") }
    dotnet @a
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $project $rid" }
}

# Windows WPF: framework-dependent + standalone
Publish-One "src/AgentBar" "win-x64" $false "out/publish/win-fd"
Publish-One "src/AgentBar" "win-x64" $true "out/publish/win-sc"
Copy-Item out/publish/win-fd/AgentBar.exe dist/release/AgentBar-win-x64.exe
Copy-Item out/publish/win-sc/AgentBar.exe dist/release/AgentBar-win-x64-standalone.exe

# Linux & macOS Avalonia tray app + CLI
foreach ($rid in @("linux-x64", "linux-arm64", "osx-x64", "osx-arm64")) {
    Publish-One "src/AgentBar.Desktop" $rid $true "out/publish/$rid"
    Copy-Item "out/publish/$rid/agentbar" "dist/release/agentbar-$rid"
}

# LF line endings: install.sh reads this file on Linux and macOS
$sums = Get-ChildItem dist/release/* | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_ -Algorithm SHA256).Hash.ToLower(), $_.Name }
[System.IO.File]::WriteAllText((Join-Path $root "dist/release/SHA256SUMS.txt"), ($sums -join "`n") + "`n")
Get-Content dist/release/SHA256SUMS.txt

if ($Publish) {
    gh release create $Tag (Get-ChildItem dist/release/*).FullName --title "AgentBar $Tag" `
        --notes "Windows, Linux, and macOS single-file releases. See README for install and security notes."
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
}
