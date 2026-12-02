# Downloads only the three files used by Nutty Bot. Install ComfyUI Portable first.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ComfyUIRoot,
    [string]$PythonExecutable = ''
)

$ErrorActionPreference = 'Stop'
$comfyPath = (Resolve-Path -LiteralPath $ComfyUIRoot).ProviderPath
if (-not (Test-Path -LiteralPath (Join-Path $comfyPath 'main.py') -PathType Leaf)) {
    throw 'ComfyUIRoot must point to the ComfyUI folder containing main.py, inside the extracted portable package.'
}
if (-not $PythonExecutable) {
    $portableParent = Split-Path -Parent $comfyPath
    $PythonExecutable = Join-Path $portableParent 'python_embeded\python.exe'
}
$pythonPath = (Resolve-Path -LiteralPath $PythonExecutable).ProviderPath
if (-not (Test-Path -LiteralPath $pythonPath -PathType Leaf)) { throw 'The isolated ComfyUI Python executable was not found.' }
$curlCommand = Get-Command curl.exe -ErrorAction Stop

# SHA256 values published by Comfy-Org on each Hugging Face file page.
# A changed upstream file must be reviewed instead of silently accepted.
$modelFiles = @(
    @{ Relative = 'diffusion_models/qwen_image_2.1_turbo_int8_convrot.safetensors'; Bytes = 7260000000L; Hash = '8144a0182964aa8403ad6dbc011db837304167d235161b9aabaa8532e967314c' },
    @{ Relative = 'text_encoders/qwen3vl_8b_int8_convrot.safetensors'; Bytes = 9350000000L; Hash = '8bfd0f6e12abf2d2d697ecc888e5e90b0d6741d6708f05799f53afa560452e8f' },
    @{ Relative = 'vae/qwen_image_2.1_vae_bf16.safetensors'; Bytes = 676000000L; Hash = 'bb21f7473051e1ac368515dd3f2e15cd44d7a11748ee8823e1ddca3e4876b7c9' }
)

$downloads = @()
$bytesNeeded = 0L
foreach ($modelFile in $modelFiles) {
    $targetPath = Join-Path (Join-Path $comfyPath 'models') $modelFile.Relative
    if (Test-Path -LiteralPath $targetPath -PathType Leaf) {
        Write-Host "Checking existing $($modelFile.Relative)..."
        if ((Get-FileHash -LiteralPath $targetPath -Algorithm SHA256).Hash -ine $modelFile.Hash) {
            throw "Existing file has an unexpected hash: $targetPath. Keep it safe and resolve the mismatch before retrying."
        }
        continue
    }
    $partialPath = "$targetPath.nutty-download.partial"
    $partialBytes = 0L
    if (Test-Path -LiteralPath $partialPath -PathType Leaf) { $partialBytes = (Get-Item -LiteralPath $partialPath).Length }
    $bytesNeeded += [Math]::Max(0L, $modelFile.Bytes - $partialBytes)
    $downloads += @{ Model = $modelFile; Target = $targetPath; Partial = $partialPath }
}

$disk = Get-Item -LiteralPath $comfyPath
$freeBytes = $disk.PSDrive.Free
if ($null -ne $freeBytes -and $freeBytes -lt ($bytesNeeded + 8GB)) {
    throw ('Not enough free space: allow about {0:N1} GB for remaining files plus 8 GB spare.' -f ($bytesNeeded / 1GB))
}
Write-Host ('Remaining download: approximately {0:N1} GB. Files are stored directly in ComfyUI; no duplicate model cache.' -f ($bytesNeeded / 1GB))

foreach ($download in $downloads) {
    $modelFile = $download.Model
    $destinationFolder = Split-Path -Parent $download.Target
    New-Item -ItemType Directory -Path $destinationFolder -Force | Out-Null
    $url = 'https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/' + $modelFile.Relative
    Write-Host "Downloading $($modelFile.Relative)..."
    & $curlCommand.Source '--location' '--fail' '--retry' '3' '--continue-at' '-' '--output' $download.Partial $url
    if ($LASTEXITCODE -ne 0) { throw 'Download interrupted. Run the same command again to resume.' }
    Write-Host 'Verifying SHA256...'
    if ((Get-FileHash -LiteralPath $download.Partial -Algorithm SHA256).Hash -ine $modelFile.Hash) {
        throw "Downloaded file hash mismatch: $($download.Partial). Do not enable the model until this is resolved."
    }
    # This is a single verified file rename within the same model directory.
    Move-Item -LiteralPath $download.Partial -Destination $download.Target
}

$config = [ordered]@{
    Enabled = $true
    ComfyDirectory = $comfyPath
    PythonExecutable = $pythonPath
    Port = 8189
    Width = 512
    Height = 512
    TimeoutSeconds = 600
    IdleTimeoutSeconds = 180
}
$configFile = Join-Path $PSScriptRoot 'NuttyBot\image-generation.local.json'
$config | ConvertTo-Json | Set-Content -LiteralPath $configFile -Encoding UTF8
Write-Host "Saved $configFile"
Write-Host 'Rebuild and restart Nutty Bot. Try: @Nutty Bot draw a tiny yellow alien on the moon'
Write-Host 'The bot keeps its hidden ComfyUI process warm for three minutes after drawing, then stops it to release RAM and VRAM.'
