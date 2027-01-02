param([string]$OutDir = (Join-Path $PSScriptRoot '../artifacts'), [switch]$Desktop)
$project = if ($Desktop) { 'desktop' } else { 'src' }
$edition = if ($Desktop) { 'GUI' } else { 'CLI' }
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$name = "LiveTraductor-$edition-test-win-x64-" + [guid]::NewGuid().ToString('N').Substring(0,8)
$out = [IO.Directory]::CreateDirectory($OutDir).FullName
$app = Join-Path $out $name
$zip = "$app.zip"
if ((Test-Path -LiteralPath $app) -or (Test-Path -LiteralPath $zip)) { throw 'Output exists' }
if ($Desktop) {
    # Unique assembly name, same RID, SDK, engine packages and models directory.
    dotnet publish (Join-Path $root 'src/LiveTraductor.csproj') -c Release -r win-x64 --self-contained true -p:AssemblyName=LiveTraductor.Cli -p:DebugType=None -o $app
    if ($LASTEXITCODE) { throw 'CLI publish failed' }
}
dotnet publish (Join-Path $root "$project/LiveTraductor.csproj") -c Release -r win-x64 --self-contained true -p:DebugType=None -o $app
if ($LASTEXITCODE) { throw 'Publish failed' }
foreach ($file in 'LiveTraductor.exe','coreclr.dll','NAudio.Wasapi.dll','runtimes/win-x64/whisper.dll','runtimes/vulkan/win-x64/ggml-vulkan-whisper.dll','runtimes/win-x64/native/avx2/llama.dll','runtimes/win-x64/native/vulkan/ggml-vulkan.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $app $file))) { throw "Missing $file" }
}
[void][IO.Directory]::CreateDirectory((Join-Path $app 'scripts'))
[void][IO.Directory]::CreateDirectory((Join-Path $app 'docs'))
foreach ($lang in 'en','es') {
    Copy-Item -LiteralPath (Join-Path $root "qa/baseline-$lang.txt") -Destination (Join-Path $app "docs/baseline-$lang.txt")
}
foreach ($file in 'README.md','docs/plan.md','docs/models.md','docs/measurements.md','scripts/Get-Models.ps1') {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination (Join-Path $app $file)
}
[void][IO.Directory]::CreateDirectory((Join-Path $app 'desktop'))
Copy-Item -LiteralPath (Join-Path $root 'desktop/README.md') -Destination (Join-Path $app 'desktop/README.md')
if ($Desktop -and !(Test-Path -LiteralPath (Join-Path $app 'PresentationFramework.dll'))) {
    throw 'Missing Windows Desktop runtime'
}
$notices = Join-Path $app 'notices'
# Copy available notices from the exact NuGet restore, never the source tree or local caches.
$assets = Get-Content -Raw -LiteralPath (Join-Path $root "$project/obj/project.assets.json") | ConvertFrom-Json
$runtimeConfig = Get-Content -Raw -LiteralPath (Join-Path $app 'LiveTraductor.runtimeconfig.json') | ConvertFrom-Json
$version = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
$runtime = [pscustomobject]@{ type='package'; path="microsoft.netcore.app.runtime.win-x64/$version" }
$packages = @($assets.libraries.PSObject.Properties.Value) + @($runtime)
if ($Desktop) {
    $desktopVersion = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App').version
    $packages += [pscustomobject]@{ type='package'; path="microsoft.windowsdesktop.app.runtime.win-x64/$desktopVersion" }
}
foreach ($package in $packages) {
    if ($package.type -ne 'package') { continue }
    foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
        $path = Join-Path $cache $package.path
        if (!(Test-Path -LiteralPath $path)) { continue }
        $dest = Join-Path $notices $package.path
        foreach ($item in (Get-ChildItem -LiteralPath $path -File)) {
            if ($item.Name -match '^(LICENSE|THIRD.?PARTY.?NOTICES)(\.txt|\.md)?$') {
                [void][IO.Directory]::CreateDirectory($dest)
                Copy-Item -LiteralPath $item.FullName -Destination $dest
            }
        }
        break
    }
}
foreach ($name in 'NAudio','LLamaSharp','ggml','reactive') {
    Copy-Item -LiteralPath (Join-Path $root "docs/licenses/$name.txt") -Destination $notices
}
if (!(Test-Path -LiteralPath (Join-Path $notices "$($runtime.path)/THIRD-PARTY-NOTICES.TXT"))) {
    throw 'Missing runtime notices'
}
if (Get-ChildItem $app -File -Recurse | Where-Object { $_.Extension -in '.gguf','.bin','.onnx','.wav','.log','.pdb' }) {
    throw 'Unexpected content in staging folder'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($item in (Get-ChildItem -LiteralPath $app -File -Recurse)) {
        $entry = $item.FullName.Substring($app.Length+1).Replace('\','/')
        if ($entry -match '^runtimes/(?!(?:vulkan/)?win-x64/)') { continue }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $item.FullName, $entry, [IO.Compression.CompressionLevel]::Fastest)
    }
} finally { $archive.Dispose() }
Write-Host "Local test build only, no models, check Visual C++ runtime on target."
Write-Output $zip
Write-Output (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
