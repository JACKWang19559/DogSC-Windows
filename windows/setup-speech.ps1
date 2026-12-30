# Pinned upstream CPU binaries and multilingual Whisper Base weights, fetched only at build time.
[CmdletBinding()]
param(
    [string]$CopyTo,
    [string]$Destination = (Join-Path $PSScriptRoot '..\.tools\speech04'),
    [string]$CacheDirectory = (Join-Path $PSScriptRoot '..\.tools\speech04cache')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$cache = [IO.Path]::GetFullPath($CacheDirectory)
$target = [IO.Directory]::CreateDirectory($Destination).FullName
$release = 'https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip'
$weights = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin'

function Get-SpeechAsset([string]$Name, [string]$Uri, [string]$Digest) {
    [IO.Directory]::CreateDirectory($cache) | Out-Null
    $file = Join-Path $cache $Name
    if ((Test-Path -LiteralPath $file -PathType Leaf) -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $Digest) {
        return $file
    }
    $temp = "$file.$([Guid]::NewGuid().ToString('N')).partial"
    try {
        & curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --retry 2 --connect-timeout 20 --max-time 900 --output $temp $Uri
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $Uri" }
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $Digest) { throw "SHA-256 mismatch: $Name" }
        Move-Item -LiteralPath $temp -Destination $file -Force
        return $file
    }
    finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
}

# Pin the exact files needed by whisper-cli. Never package arbitrary files from the cache.
$checksums = @{
    'ggml-base.bin' = '60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe'
    'ggml-base.dll' = '8d39c07aa87336605b9f635a620dca54717a05ee469a0a8360a98548c13f79f0'
    'ggml-cpu-alderlake.dll' = 'ad8f82b0844638d32ae3430164253c2959c6ced3df91dfe537bf4a4659a78192'
    'ggml-cpu-cannonlake.dll' = 'ee77279108cabd969f343d59e1b276cd4865e253fd9a95ff2964a3ffc8deb1e1'
    'ggml-cpu-cascadelake.dll' = '5fc36128c3fd4bdd9695a15a6fb107f0ddae8dfdfff5ebeb2c164cb86fab6c44'
    'ggml-cpu-haswell.dll' = '4f73242546d21ac9d969d7f0b65b59425b6735f200a282217e4bcdb1241b7412'
    'ggml-cpu-icelake.dll' = '0c81fb0c1eb667d16704db6769746452204765948e0acccf5a4ac0c24d48de87'
    'ggml-cpu-sandybridge.dll' = '7359322839c10611644a5f4905ae2bf94727f0d75199f7952c0156bbc07428a4'
    'ggml-cpu-skylakex.dll' = '1677c24c9dfc47e78af1a23151c39d7275198bc6195c6d3c6b303ab845527d48'
    'ggml-cpu-sse42.dll' = '12750ca1f363f89aac65897eec07e263f529fd4935d0ee12922663c7904b95e2'
    'ggml-cpu-x64.dll' = 'c693e520294a5c4c664676d32a5adbd4dd4afc737abd7f722299833d46807ad1'
    'ggml.dll' = '854b3c776bf7b5dfe12dc64206a81fece241582d49adff87346b934e1f006361'
    'LICENSE-OpenAI.txt' = 'b5d65a59060e68c4ff940e1eddfa6f94b2d68fdf58ed7f4dd57721c997e35e9d'
    'LICENSE-whisper.cpp.txt' = '94f29bbed6a22c35b992c5c6ebf0e7c92f13b836b90f36f461c9cf2f0f1d010d'
    'whisper-cli.exe' = '5d6dfed3346283b7deda6059540903c9fcffb438bdb9691dbbef8703215e74ab'
    'whisper.dll' = '9b97c86cc0980bf630c673916b2ab7a3f8f591bc8ed59361210d21d111b61e79'
}
function Test-SpeechFile([string]$Dir, [string]$Name) {
    $path = Join-Path $Dir $Name
    return (Test-Path -LiteralPath $path -PathType Leaf) -and
        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $checksums[$Name]
}
$binaries = @($checksums.Keys | Where-Object { $_ -match '\.(exe|dll)$' })
if ($binaries | Where-Object { !(Test-SpeechFile $target $_) }) {
    # Digest published by the ggml-org GitHub release API for b5907.
    $zip = Get-SpeechAsset 'whisper-bin-x64.zip' $release 'ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b'
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($name in $binaries) {
            $entry = $archive.GetEntry("Release/$name")
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $target $name), $true)
            if (!(Test-SpeechFile $target $name)) { throw "Invalid extracted runtime: $name" }
        }
    }
    finally { $archive.Dispose() }
}

# Weight checksum from LFS metadata for the pinned model revision.
$direct = @{
    'ggml-base.bin' = $weights
    'LICENSE-whisper.cpp.txt' = 'https://raw.githubusercontent.com/ggml-org/whisper.cpp/b5907/LICENSE'
    'LICENSE-OpenAI.txt' = 'https://raw.githubusercontent.com/openai/whisper/86098128c0b4f24f0e2aa2994de830614b474227/LICENSE'
}
foreach ($name in $direct.Keys) {
    if (!(Test-SpeechFile $target $name)) {
        $file = Get-SpeechAsset $name $direct[$name] $checksums[$name]
        Copy-Item -LiteralPath $file -Destination $target -Force
        if (!(Test-SpeechFile $target $name)) { throw "Invalid speech asset: $name" }
    }
}
@"
whisper.cpp CPU x64 b5907 (MIT, see LICENSE-whisper.cpp.txt)
https://github.com/ggml-org/whisper.cpp/releases/tag/b5907
$release
Whisper multilingual Base (MIT, see LICENSE-OpenAI.txt)
https://github.com/openai/whisper#license
https://github.com/ggml-org/whisper.cpp/blob/b5907/models/download-ggml-model.sh
$weights
"@ | Set-Content -LiteralPath (Join-Path $target 'SOURCES.txt') -Encoding ascii
if ($CopyTo) {
    $out = [IO.Directory]::CreateDirectory($CopyTo).FullName
    foreach ($name in @($checksums.Keys) + 'SOURCES.txt') {
        Copy-Item -LiteralPath (Join-Path $target $name) -Destination $out -Force
    }
    foreach ($name in $checksums.Keys) {
        if (!(Test-SpeechFile $out $name)) { throw "Invalid staged speech runtime: $name" }
    }
}
Write-Host "Offline speech runtime ready in $target"
