# Builds the release download: one self-contained .exe (no .NET install needed) plus a .zip with the licences.
# Usage:  .\publish.ps1            (version is read from src\PdfMarkupPro.csproj)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$proj = Get-Content .\src\PdfMarkupPro.csproj
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$name = "DOrlos-PDF-Markup-Pro-v$version-win-x64"

Remove-Item .\publish, .\dist -Recurse -Force -ErrorAction SilentlyContinue

# IncludeAllContentForSelfExtract is needed: WPF's DirectWriteForwarder.dll can't load from inside the bundle (the SDK warns; ignore it).
dotnet publish .\src\PdfMarkupPro.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o .\publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

New-Item -ItemType Directory .\dist | Out-Null
Copy-Item .\publish\PdfMarkupPro.exe ".\dist\$name.exe"
$iscc = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) { throw "Inno Setup compiler not found: $iscc" }
& $iscc "/DAppVersion=$version" .\installer.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup build failed" }
$stage = Join-Path $env:TEMP $name
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $stage | Out-Null
Copy-Item .\publish\PdfMarkupPro.exe, .\LICENSE, .\THIRD-PARTY-NOTICES.md $stage
Copy-Item .\src\Licenses\ALL-LICENSES.txt (Join-Path $stage 'THIRD-PARTY-LICENSES.txt')
Compress-Archive -Path "$stage\*" -DestinationPath ".\dist\$name.zip"
Remove-Item $stage -Recurse -Force

Get-ChildItem .\dist | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    "{0}  {1:N1} MB  SHA256 {2}" -f $_.Name, ($_.Length / 1MB), $hash
}
