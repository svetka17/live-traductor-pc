param([Parameter(Mandatory)][string]$AppDir)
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

Get-VerifiedModel 'https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862/Hy-MT3-1.8B-Q4_K_M.gguf' 'bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942'
Get-VerifiedModel 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin' '60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe'
