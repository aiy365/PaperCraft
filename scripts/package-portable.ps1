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
$publishDirectory = [System.IO.Path]::GetFullPath(
    (Join-Path -Path $artifactsRoot -ChildPath $packageName))
$zipPath = [System.IO.Path]::GetFullPath(
    (Join-Path -Path $artifactsRoot -ChildPath "$packageName.zip"))
$artifactsPrefix = $artifactsRoot.TrimEnd(
    [System.IO.Path]::DirectorySeparatorChar,
    [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar

if (-not $publishDirectory.StartsWith(
        $artifactsPrefix,
        [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to publish outside the repository artifacts directory: $publishDirectory"
}

New-Item -ItemType Directory -Path $artifactsRoot -Force | Out-Null
if (Test-Path -LiteralPath $publishDirectory) {
    Remove-Item -LiteralPath $publishDirectory -Recurse -Force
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
        -o $publishDirectory `
        -p:Version=$Version `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:PublishReadyToRun=true
    if ($LASTEXITCODE -ne 0) {
        throw "PaperCraft publish failed with exit code $LASTEXITCODE."
    }

    Copy-Item -LiteralPath README.md -Destination (
        Join-Path -Path $publishDirectory -ChildPath 'README.md')
    Copy-Item -LiteralPath LICENSE -Destination (
        Join-Path -Path $publishDirectory -ChildPath 'LICENSE')

    $forbiddenExtensions = @(
        '.cs',
        '.csproj',
        '.env',
        '.log',
        '.pcraft',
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
        Get-ChildItem -LiteralPath $publishDirectory -Recurse -File |
            Where-Object {
                $forbiddenExtensions -contains $_.Extension.ToLowerInvariant() -or
                $_.Name.Equals(
                    'settings.json',
                    [System.StringComparison]::OrdinalIgnoreCase) -or
                $_.FullName -match '[\\/](Recovery|logs?)[\\/]'
            }
    )
    if ($forbiddenFiles.Count -gt 0) {
        $relativePaths = $forbiddenFiles |
            ForEach-Object {
                [System.IO.Path]::GetRelativePath(
                    $publishDirectory,
                    $_.FullName)
            } |
            Sort-Object
        throw "Refusing to package private or source files: $($relativePaths -join ', ')"
    }

    Compress-Archive -Path (
        Join-Path -Path $publishDirectory -ChildPath '*') `
        -DestinationPath $zipPath `
        -CompressionLevel Optimal
}
finally {
    Pop-Location
}

Write-Output "Portable package created: $zipPath"
