# Builds the Go backend and the WinUI 3 app into .\dist.
# Needs Go and the .NET 10 SDK.
# -Light leaves out the .NET and Windows App SDK runtimes (output in .\dist-light);
# the PC running it must already have both.
param([switch]$Light)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Test-Path db.go)) {
    Write-Host 'Fetching title database...'
    $database = (Invoke-WebRequest 'https://napi.v10lator.de/db?t=go' -UserAgent 'NUSspliBuilder/2.2').Content
    if ($database -is [byte[]]) { $database = [Text.Encoding]::UTF8.GetString($database) }
    if ($database -match 'var titleEntry =') {
        $database = $database -replace '(?s)type TitleEntry struct.*?\}', ''
        $database = ($database -replace 'var titleEntry =', 'func init() { TitleDatabase =') + "`n}`n"
    }
    Set-Content db.go $database -Encoding utf8NoBOM
}

go build -trimpath -ldflags '-s -w' -o app\backend\wiiu-backend.exe .\cmd\backend
if ($LASTEXITCODE) { throw 'backend build failed' }

$out = if ($Light) { 'dist-light' } else { 'dist' }
$bundle = (-not $Light).ToString().ToLower()
# Both variants share obj\, so stale output from the other one must not leak in.
Remove-Item appin, app\obj, $out -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish app\WiiUDownloader.csproj -c Release -p:Platform=x64 --self-contained $bundle -p:WindowsAppSDKSelfContained=$bundle -p:DebugType=none -o $out
if ($LASTEXITCODE) { throw 'app build failed' }

Copy-Item LICENSE, README.md $out

Write-Host "Done: $PSScriptRoot\$out\WiiUDownloader.exe"
