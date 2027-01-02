param(
    [Parameter(Mandatory)][string]$AppDir,
    [ValidateSet('Hy', 'Opus', 'Tiny', 'OpusEn', 'TinyEn', 'BaseAsr', 'TinyAsr', 'EnglishBase', 'EnglishTiny', 'EnglishBaseAsr', 'EnglishTinyAsr', 'Small', 'SmallEn', 'EnglishSmall', 'SmallHy', 'EnglishSmallHy', 'SmallAsr', 'EnglishSmallAsr', 'All')][string]$Profile = 'Hy',
    [switch]$Kv
)
$ErrorActionPreference = 'Stop'
if ($Kv -and $Profile -notin 'Tiny','Opus','Small','TinyEn','OpusEn','EnglishTiny','EnglishBase','SmallEn','EnglishSmall','All') {
    throw 'KV Cache requires an OPUS translation profile.'
}
$ProgressPreference = 'SilentlyContinue'
$folder = Join-Path (Resolve-Path -LiteralPath $AppDir).Path 'models'
[void][IO.Directory]::CreateDirectory($folder)

function Get-VerifiedModel([string]$Uri, [string]$Sha256) {
    $file = Join-Path $folder ($Uri.Split('/')[-1])
    if (Test-Path -LiteralPath $file) {
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Sha256) {
            throw "Unexpected existing file. Move it aside first: $file"
        }
    } else {
        $part = "$file.$([guid]::NewGuid()).part"
        try {
            Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $part
            if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $Sha256) {
                throw 'SHA-256 mismatch'
            }
            [IO.File]::Move($part, $file)
        } finally {
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
        }
    }
    Write-Output "Verified $([IO.Path]::GetFileName($file))"
}

if ($Profile -in 'Hy','SmallHy','EnglishSmallHy','All') {
    Get-VerifiedModel 'https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862/Hy-MT3-1.8B-Q4_K_M.gguf' 'bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942'
}
if ($Profile -in 'Hy','Opus','OpusEn','BaseAsr','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin' '60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe'
}
if ($Profile -in 'Tiny','TinyEn','TinyAsr','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-tiny.bin' 'be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21'
}
if ($Profile -in 'EnglishBase','EnglishBaseAsr','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.en.bin' 'a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002'
}
if ($Profile -in 'EnglishTiny','EnglishTinyAsr','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-tiny.en.bin' '921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f'
}
$models = $folder
if ($Profile -in 'Small','SmallEn','SmallHy','SmallAsr','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin' 'ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb'
}
if ($Profile -in 'EnglishSmall','EnglishSmallHy','EnglishSmallAsr','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small.en-q5_1.bin' 'bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30'
}
if ($Profile -in 'Tiny','Opus','Small','All') {
    $folder = Join-Path $folder 'opus'
    [void][IO.Directory]::CreateDirectory($folder)
    $repo = 'https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85'
    Get-VerifiedModel "$repo/source.spm" 'b309d8a58c506172b66c39fdd552a89792f3fb256f09e0e9a3dbfc0faefa636f'
    Get-VerifiedModel "$repo/vocab.json" 'd81cea81bca9898107f3eb07dfaed23252d4f922dec7552af7039a821a756db1'
    Get-VerifiedModel "$repo/onnx/encoder_model_quantized.onnx" '04702c95f2380c074b9458735fffe44b095ef1a7632f0e13a7f7c7440d995241'
    Get-VerifiedModel "$repo/onnx/decoder_model_quantized.onnx" '648cc96da4127a7ad9623e0d7f6da5c103a4438c64c697cb4fe9ff76148f7819'
    if ($Kv) { Get-VerifiedModel "$repo/onnx/decoder_with_past_model_quantized.onnx" 'e45661b741c29deffac10e90913b2ce2810b11669c9124b3a79410eeab5f3f02' }
}

if ($Profile -in 'TinyEn','OpusEn','EnglishTiny','EnglishBase','SmallEn','EnglishSmall','All') {
    $folder = Join-Path $models 'opus-en'
    [void][IO.Directory]::CreateDirectory($folder)
    $repo = 'https://huggingface.co/Xenova/opus-mt-en-ru/resolve/e050376e960175e8ddc5cff85025dc8436cddd68'
    Get-VerifiedModel "$repo/source.spm" '16bebef1389a0b8ab452772c4e35b9e605e5713f8ac7baa71ca701394eaa086d'
    Get-VerifiedModel "$repo/vocab.json" '5cf0d95d930d8d3e783c9e2f46a72f08b43a18060dab4ddefbcb66a733efedcb'
    Get-VerifiedModel "$repo/onnx/encoder_model_quantized.onnx" '97f28d8295d231b7da721ded06fa8c034787df2122cd8f85b904abdc4d15bd53'
    Get-VerifiedModel "$repo/onnx/decoder_model_quantized.onnx" '7e4e602c31130176b086cd4bf31d6d08d44a6a367617e910870e0ea3e5408574'
    if ($Kv) { Get-VerifiedModel "$repo/onnx/decoder_with_past_model_quantized.onnx" '7946cca821e951629360b4bd12e7965318f777c06c4f0d5443c82197b3b8f169' }
}
