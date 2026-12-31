param([string]$Out, [string]$Cache)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (!$Out) { $Out = Join-Path $root 'dist\skim' }
if (!$Cache) { $Cache = Join-Path $root '.cache' }
New-Item -ItemType Directory -Force -Path $Out,$Cache | Out-Null
$Out = (Resolve-Path $Out).Path
$Cache = (Resolve-Path $Cache).Path
$tools = Join-Path $Out 'tools'
$licenses = Join-Path $Out 'licenses'
New-Item -ItemType Directory -Force -Path $tools,$licenses | Out-Null
$manifest = Get-Content "$root\engine.json" -Raw | ConvertFrom-Json
foreach ($entry in $manifest.psobject.Properties) {
    $name = $entry.Name
    $zip = "$Cache\$name.zip"
    if (!(Test-Path $zip) -or (Get-FileHash $zip).Hash -ne $entry.Value.sha256) {
        curl.exe -fsSL --retry 3 -o $zip $entry.Value.url
        if ($LASTEXITCODE -or (Get-FileHash $zip).Hash -ne $entry.Value.sha256) {
            throw "Could not verify $name"
        }
    }
    $folder = "$tools\$name"
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    if ($name -eq 'ffmpeg') {
        tar.exe -xf $zip -C $folder --strip-components=1 --exclude "*/bin/ffplay.exe" '*/bin/*' '*/LICENSE.txt'
    } else {
        tar.exe -xf $zip -C $folder
    }
    if ($LASTEXITCODE) { throw "Could not extract $name" }
}
Copy-Item "$root\assets\*.txt","$root\engine.json" $licenses
dotnet publish "$root\src\Skim.csproj" -c Release -o $Out
if ($LASTEXITCODE) { throw 'Publish failed' }
$assets = Get-Content "$root\src\obj\project.assets.json" -Raw | ConvertFrom-Json
$packages = $assets.packageFolders.psobject.Properties.Name | Select-Object -First 1
$runtime = $assets.project.frameworks.psobject.Properties.Value.downloadDependencies | Where-Object name -eq 'Microsoft.NETCore.App.Runtime.win-x64' | Select-Object -First 1
if ($runtime.version -match '(\d+\.\d+\.\d+)') {
    $version = $Matches[1]
    Copy-Item "$packages\microsoft.netcore.app.runtime.win-x64\$version\LICENSE.TXT" "$licenses\dotnet.txt"
    Copy-Item "$packages\microsoft.netcore.app.runtime.win-x64\$version\THIRD-PARTY-NOTICES.TXT" "$licenses\dotnet-notices.txt"
    Copy-Item "$packages\microsoft.windowsdesktop.app.runtime.win-x64\$version\LICENSE" "$licenses\windowsdesktop.txt"
} else { throw 'Could not locate runtime notices' }
Write-Output "$Out\skim.exe"
