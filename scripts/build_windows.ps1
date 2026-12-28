# 一键编译 Windows 单文件原生 EXE（需要 .NET 10 SDK）
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $root 'windows-app\QuarkPoolDownloader.csproj'
$outDir = Join-Path $root 'release\windows'

dotnet publish $proj -c Release -r win-x64 --no-self-contained `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $outDir

Write-Host "Build OK: $outDir\ZZA夸克下载器.exe" -ForegroundColor Green

