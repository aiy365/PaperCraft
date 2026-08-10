[CmdletBinding()]
param(
    [Parameter()]
    [ValidatePattern('^[0-9A-Za-z][0-9A-Za-z._-]*$')]
    [string]$Version = 'dev',

    [Parameter()]
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [System.IO.Path]::GetFullPath(
    (Join-Path -Path $PSScriptRoot -ChildPath '..'))
$artifactsRoot = [System.IO.Path]::GetFullPath(
    (Join-Path -Path $repositoryRoot -ChildPath 'artifacts'))
$packageName = "PaperCraft-win-x64-$Version"
$stagingDirectory = [System.IO.Path]::GetFullPath(
    (Join-Path -Path $artifactsRoot -ChildPath ".$packageName-staging-$PID"))
$zipPath = [System.IO.Path]::GetFullPath(
    (Join-Path -Path $artifactsRoot -ChildPath "$packageName.zip"))
$artifactsPrefix = $artifactsRoot.TrimEnd(
    [System.IO.Path]::DirectorySeparatorChar,
    [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar

if (-not $stagingDirectory.StartsWith(
        $artifactsPrefix,
        [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to publish outside the repository artifacts directory: $stagingDirectory"
}

New-Item -ItemType Directory -Path $artifactsRoot -Force | Out-Null
if (Test-Path -LiteralPath $stagingDirectory) {
    Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}

if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Push-Location -LiteralPath $repositoryRoot
try {
    if (-not $SkipTests) {
        dotnet test PaperCraft.slnx -c Release
        if ($LASTEXITCODE -ne 0) {
            throw "PaperCraft tests failed with exit code $LASTEXITCODE."
        }
    }

    dotnet publish src/PaperCraft.App/PaperCraft.App.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -o $stagingDirectory `
        -p:Version=$Version `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:PublishReadyToRun=true
    if ($LASTEXITCODE -ne 0) {
        throw "PaperCraft publish failed with exit code $LASTEXITCODE."
    }

    Copy-Item -LiteralPath README.md -Destination (
        Join-Path -Path $stagingDirectory -ChildPath 'README.md')
    Copy-Item -LiteralPath LICENSE -Destination (
        Join-Path -Path $stagingDirectory -ChildPath 'LICENSE')
    $packagedDocsDirectory = Join-Path -Path $stagingDirectory -ChildPath 'docs'
    $packagedImagesDirectory = Join-Path -Path $packagedDocsDirectory -ChildPath 'images'
    New-Item -ItemType Directory -Path $packagedImagesDirectory -Force | Out-Null
    Copy-Item -LiteralPath docs\AI_CONFIGURATION.md -Destination (
        Join-Path -Path $packagedDocsDirectory -ChildPath 'AI_CONFIGURATION.md')
    Copy-Item -LiteralPath docs\images\papercraft-main-v0.1.0.png -Destination (
        Join-Path -Path $packagedImagesDirectory -ChildPath 'papercraft-main-v0.1.0.png')
    Copy-Item -LiteralPath docs\images\papercraft-social-preview.png -Destination (
        Join-Path -Path $packagedImagesDirectory -ChildPath 'papercraft-social-preview.png')

    $forbiddenExtensions = @(
        '.cs',
        '.csproj',
        '.db',
        '.env',
        '.log',
        '.pdb',
        '.pem',
        '.pfx',
        '.sln',
        '.slnx',
        '.suo',
        '.user',
        '.xaml'
    )
    $forbiddenFiles = @(
        Get-ChildItem -LiteralPath $stagingDirectory -Recurse -File |
            Where-Object {
                $forbiddenExtensions -contains $_.Extension.ToLowerInvariant() -or
                $_.Name.Equals(
                    'settings.json',
                    [System.StringComparison]::OrdinalIgnoreCase) -or
                $_.FullName -match '[\\/]logs?[\\/]'
            }
    )
    if ($forbiddenFiles.Count -gt 0) {
        $relativePaths = $forbiddenFiles |
            ForEach-Object {
                [System.IO.Path]::GetRelativePath(
                    $stagingDirectory,
                    $_.FullName)
            } |
            Sort-Object
        throw "Refusing to package private or source files: $($relativePaths -join ', ')"
    }

    Compress-Archive -Path (
        Join-Path -Path $stagingDirectory -ChildPath '*') `
        -DestinationPath $zipPath `
        -CompressionLevel Optimal
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $stagingDirectory) {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
    }
}

Write-Output "Portable package created: $zipPath"
