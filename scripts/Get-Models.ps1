param(
    [Parameter(Mandatory)][string]$AppDir,
    [ValidateSet('Hy', 'Opus', 'Tiny', 'All')][string]$Profile = 'Hy'
)
$ErrorActionPreference = 'Stop'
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

if ($Profile -in 'Hy','All') {
    Get-VerifiedModel 'https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862/Hy-MT3-1.8B-Q4_K_M.gguf' 'bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942'
}
if ($Profile -in 'Hy','Opus','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin' '60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe'
}
if ($Profile -in 'Tiny','All') {
    Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-tiny.bin' 'be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21'
}
if ($Profile -ne 'Hy') {
    $folder = Join-Path $folder 'opus'
    [void][IO.Directory]::CreateDirectory($folder)
    $repo = 'https://huggingface.co/Xenova/opus-mt-es-ru/resolve/268ccd60bde3cabde17068d482ca6930512f1a85'
    Get-VerifiedModel "$repo/source.spm" 'b309d8a58c506172b66c39fdd552a89792f3fb256f09e0e9a3dbfc0faefa636f'
    Get-VerifiedModel "$repo/vocab.json" 'd81cea81bca9898107f3eb07dfaed23252d4f922dec7552af7039a821a756db1'
    Get-VerifiedModel "$repo/onnx/encoder_model_quantized.onnx" '04702c95f2380c074b9458735fffe44b095ef1a7632f0e13a7f7c7440d995241'
    Get-VerifiedModel "$repo/onnx/decoder_model_quantized.onnx" '648cc96da4127a7ad9623e0d7f6da5c103a4438c64c697cb4fe9ff76148f7819'
}
