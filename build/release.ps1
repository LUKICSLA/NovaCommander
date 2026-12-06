<#
.SYNOPSIS
  Builds the Nova Commander installer and update packages with Velopack

.EXAMPLE
  # local build only (output in .\Releases)
  .\build\release.ps1 -Version 2.1.0

.EXAMPLE
  # publish to GitHub Releases with delta updates
  .\build\release.ps1 -Version 2.2.0 -GithubRepo https://github.com/LUKICSLA/NovaCommander -Token $env:GITHUB_TOKEN

.EXAMPLE
  # own server or share: copy the output where UpdateFeed points
  .\build\release.ps1 -Version 2.2.0 -OutputDir \\server\share\novacommander
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$GithubRepo = "",   # e.g. https://github.com/LUKICSLA/NovaCommander
    [string]$Token = "",
    [string]$OutputDir = "Releases",
    [string]$Runtime = "win-x64",
    [string]$VpkVersion = "1.2.161"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    Write-Host "▶ vpk $VpkVersion" -ForegroundColor Magenta
    dotnet tool update -g vpk --version $VpkVersion | Out-Null

    $publish = Join-Path $root "publish\$Runtime"
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

    Write-Host "▶ dotnet publish $Version ($Runtime, self-contained, ReadyToRun)" -ForegroundColor Magenta
    dotnet publish NovaCommander.csproj -c Release -r $Runtime --self-contained true `
        -p:Version=$Version -p:PublishReadyToRun=true -o $publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

    if ($GithubRepo) {
        Write-Host "▶ downloading the previous release (for delta packages)" -ForegroundColor Magenta
        vpk download github --repoUrl $GithubRepo --token $Token -o $OutputDir
    }

    Write-Host "▶ vpk pack" -ForegroundColor Magenta
    vpk pack --packId NovaCommander --packVersion $Version --packDir $publish --mainExe NovaCommander.exe `
        --packTitle "Nova Commander" --packAuthors "LUKICSLA" --icon "Assets\NovaCommander.ico" -o $OutputDir
    if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

    if ($GithubRepo) {
        Write-Host "▶ uploading to GitHub Releases" -ForegroundColor Magenta
        vpk upload github --repoUrl $GithubRepo --token $Token --publish `
            --releaseName "Nova Commander $Version" --tag "v$Version" -o $OutputDir
    }

    Write-Host "✓ Done - installer: $OutputDir\NovaCommander-win-Setup.exe" -ForegroundColor Green
}
finally { Pop-Location }
