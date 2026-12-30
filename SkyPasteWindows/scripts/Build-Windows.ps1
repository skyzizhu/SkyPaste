param(
    [ValidateSet('x64')][string]$Architecture = 'x64',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.1.0',
    [string]$Iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [string]$OutputDirectory,
    [switch]$DownloadRuntime
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $root 'output' }
if (-not (Test-Path -LiteralPath $Iscc -PathType Leaf)) {
    throw 'Inno Setup 6 was not found. Provide the path to ISCC.exe with -Iscc.'
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
$publish = Join-Path $output $(if ($DownloadRuntime) { "publish-$Architecture-online" } else { "publish-$Architecture" })
$selfContained = if ($DownloadRuntime) { 'false' } else { 'true' }
$project = Join-Path $root 'src/SkyPaste/SkyPaste.csproj'
$publishArgs = @('-c', 'Release', '-r', "win-$Architecture", '--self-contained', $selfContained,
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    "-p:Version=$Version", "-p:FileVersion=$Version")

# Inno Setup compresses the whole bundle. Compressing assemblies first defeats its dictionary.
dotnet publish $project @publishArgs -p:EnableCompressionInSingleFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $Architecture." }

$installerDefines = @("/O$output", "/DMyAppVersion=$Version", "/DMyPublishDir=$publish")
if ($DownloadRuntime) {
    $installerDefines += '/DDownloadRuntime=1'
} else {
    # Portable users keep the executable itself, so keep its internal compression.
    $portable = Join-Path $output "portable-$Architecture"
    dotnet publish $project @publishArgs --no-restore -p:EnableCompressionInSingleFile=true -o $portable
    if ($LASTEXITCODE -ne 0) { throw "Portable publish failed for $Architecture." }
    Compress-Archive -LiteralPath (Join-Path $portable 'SkyPaste.exe'), (Join-Path $root '../LICENSE') `
        -DestinationPath (Join-Path $output "SkyPaste-$Version-windows-$Architecture-portable.zip") -Force
}
& $Iscc @installerDefines (Join-Path $root 'installer/SkyPaste.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for $Architecture." }
