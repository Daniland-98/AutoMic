param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework C# compiler for x64 is required.'
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$executable = Join-Path $OutputDirectory 'AutoMic.exe'
$icon = Join-Path $PSScriptRoot 'AutoMic.ico'
$trayIcon = Join-Path $PSScriptRoot 'AutoMic-tray.ico'
$license = Join-Path $PSScriptRoot 'LICENSE'
$sources = @('AssemblyInfo.cs', 'Program.cs', 'AudioEngine.cs', 'CoreAudio.cs', 'LocalText.cs', 'HotkeyDialog.cs') | ForEach-Object {
    Join-Path $PSScriptRoot $_
}
$options = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/unsafe', '/codepage:65001',
    "/out:$executable", "/win32icon:$icon", "/resource:$icon,AutoMic.Icon", "/resource:$trayIcon,AutoMic.TrayIcon",
    "/resource:$license,AutoMic.License",
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Xml.dll')
& $compiler @options @sources
if ($LASTEXITCODE -ne 0) {
    throw "AutoMic build failed with exit code $LASTEXITCODE."
}
Write-Output $executable
