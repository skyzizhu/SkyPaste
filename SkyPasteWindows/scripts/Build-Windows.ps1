param(
    [ValidateSet('x64')][string]$Architecture = 'x64',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.1.0',
    [string]$Iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [switch]$DownloadRuntime
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'output'
if (-not (Test-Path -LiteralPath $Iscc -PathType Leaf)) {
    throw 'Inno Setup 6 was not found. Provide the path to ISCC.exe with -Iscc.'
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
$publish = Join-Path $output $(if ($DownloadRuntime) { "publish-$Architecture-online" } else { "publish-$Architecture" })
$selfContained = if ($DownloadRuntime) { 'false' } else { 'true' }
dotnet publish (Join-Path $root 'src/SkyPaste/SkyPaste.csproj') -c Release -r "win-$Architecture" `
    --self-contained $selfContained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    "-p:EnableCompressionInSingleFile=$selfContained" "-p:Version=$Version" "-p:FileVersion=$Version" -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $Architecture." }

$installerDefines = @("/DMyAppVersion=$Version", "/DMyPublishDir=$publish")
if ($DownloadRuntime) {
    $installerDefines += '/DDownloadRuntime=1'
} else {
    Compress-Archive -LiteralPath (Join-Path $publish 'SkyPaste.exe') `
        -DestinationPath (Join-Path $output "SkyPaste-$Version-windows-$Architecture-portable.zip") -Force
}
& $Iscc @installerDefines (Join-Path $root 'installer/SkyPaste.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for $Architecture." }
