# Builds the Go backend and the WinUI 3 app into .\dist.
# Needs Go and the .NET 10 SDK.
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

dotnet publish app\WiiUDownloader.csproj -c Release -p:Platform=x64 --self-contained -o dist
if ($LASTEXITCODE) { throw 'app build failed' }

Copy-Item LICENSE, README.md dist

Write-Host "Done: $PSScriptRoot\dist\WiiUDownloader.exe"
