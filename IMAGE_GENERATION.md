# Local image generation

Nutty Bot can send one generated PNG in response to a direct mention such as:

```text
@Nutty Bot draw a little yellow alien named Gio on the moon
@Nutty Bot generate an image of a cat running a casino
```

Explicit drawing requests bypass the language model and Fortnite tool. Poems,
song requests and ordinary conversation retain the existing chat path. This first
version generates from text; it does not edit attachments or interpret images.

## Hardware and storage

This PC has an RTX 3060 with 12 GB VRAM and 32 GB system RAM. The model is
**Qwen-Image-2.1 Turbo**, using Comfy-Org's INT8 files and its eight-step schedule.

| File | Approximate download |
| --- | ---: |
| Turbo diffusion model | 7.26 GB |
| Qwen3-VL text encoder | 9.35 GB |
| Image VAE | 0.68 GB |
| Total weights | 17.3 GB |

Allow roughly **30–40 GB for ComfyUI, its Python/PyTorch runtime and the models**;
this is a planning allowance, not a measured installation size. Keep extra space
for Windows and its pagefile. Delete the downloaded portable archive after
extraction if you need to reclaim that duplicate storage. Model downloads go
directly to ComfyUI's model folders, without a second Hugging Face cache.

Start with 512×512, one image. The encoder and VAE run on the CPU; the diffusion
model uses ComfyUI memory management with a 2 GB VRAM reserve. The additional
prompt-enhancement model is omitted. The bot unloads its Ollama chat model before
drawing and serializes chat/image work through one gate.

This is a conservative **trial configuration**, not a verified VRAM requirement
or speed guarantee. The available RAM measured during setup was around 13 GB,
so close games/heavy applications before the first test. Offloading can be slow
and may use the Windows pagefile. Actual peak RAM/VRAM, image quality at 512×512
and generation time need a real generation on this PC.

## Install

1. Get **ComfyUI Portable for Windows**, the NVIDIA CUDA 13.0 / Python 3.13 package,
   from https://docs.comfy.org/installation/comfyui_portable_windows.
   Extract it, for example to `D:\ComfyUI_windows_portable`. Use its included
   `python_embeded`; do not upgrade the PC's existing global Python/PyTorch.
2. Run `run_nvidia_gpu.bat` once to check ComfyUI starts. Its normal browser URL
   is `http://127.0.0.1:8188`. Close it after checking startup. The bot uses its own
   process on port 8189.
3. Qwen-Image-2.1 needs a current ComfyUI version. If the package lacks
   `TextEncodeQwenImage21`, use `update\update_comfyui.bat` in the portable folder.
   No extra custom nodes are required.
4. From this repository in PowerShell, download the three model files:

   ```powershell
   .\Setup-ImageGeneration.ps1 -ComfyUIRoot 'D:\ComfyUI_windows_portable\ComfyUI'
   ```

   Use the actual extraction path. The script checks free space and SHA256 hashes,
   resumes interrupted downloads, skips existing verified files, and writes
   `NuttyBot\image-generation.local.json`. If Windows blocks an unsigned script,
   inspect it first and run this invocation with a process-only policy override:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Setup-ImageGeneration.ps1 -ComfyUIRoot 'D:\ComfyUI_windows_portable\ComfyUI'
   ```

5. Rebuild and restart Nutty Bot. The configuration is copied beside its executable
   during the build. Tag it with a drawing request. The Discord bot needs
   **Attach Files** in the channel. The first request includes Python startup and
   model loading, and may take minutes. Default total timeout: ten minutes.

The feature stays disabled when `image-generation.local.json` is absent. The
example configuration documents the defaults. Paths and port are owner settings;
Discord prompts cannot choose executables, URLs, graph nodes or model files.

## Lifetime and errors

Only the bot's dedicated ComfyUI process is managed. It binds to localhost, has
custom/paid API nodes disabled, and refuses an occupied port. The first drawing
starts the process. After each successful drawing it stays warm for **three
minutes**, and each new successful drawing restarts that idle countdown. ComfyUI's
default RAM-pressure cache can retain models between requests. An idle callback
cannot stop a drawing that is in progress.

Set `IdleTimeoutSeconds` in `NuttyBot/image-generation.local.json` to change the
window (default `180`, maximum `1800`). Set it to `0` to stop after each drawing.
Older configuration files without this property also use the three-minute
default. Rebuild and restart the bot after editing its source configuration.

Normal chat requests ask the bot's own ComfyUI process to unload its GPU models,
retaining its process and CPU-side cache. The bot confirms the GPU reservation
has dropped before asking Ollama for a reply. If release cannot be confirmed
within five seconds, it stops its ComfyUI process before continuing. Chat does
not reset the drawing idle timer. Image models can still occupy RAM/VRAM during
the idle window; their retention depends on ComfyUI memory management and memory
pressure, so a warm process does not guarantee every model remains resident.

The process stops after the idle window, generation failure, timeout or bot
shutdown; a Windows kill-on-close job also ties it to the bot's process lifetime.
No manual ComfyUI window is required. PNG uploads are limited to 8 MiB and must
match the requested dimensions. Each downloaded PNG and its request history are
removed after generation; the owned temporary directory is removed when the
runtime exits, so a continuously warm session does not accumulate a gallery.

An error is logged on the bot console and gets a short Discord reply. A missing
model or workflow validation error usually means the files are in the wrong
folders or ComfyUI needs updating. A memory error means this configuration needs
more free RAM/VRAM or a lighter model; downloading alone does not establish fit.

## Verification and current status

```powershell
dotnet build NuttyBot.slnx
dotnet run --project tests/OllamaChatChecks
dotnet run --project tests/ImageGenerationChecks
```

Automated image checks use fake HTTP and a fake runtime for routing, bounded
workflow settings, queue/history handoff, upload guards, cancellation and error
cleanup. A controllable clock covers process reuse, reset/expiry of idle timers,
stale callbacks during generation, shutdown while idle or active, recovery from
failure, and GPU release before chat. A separate Windows check starts a
disposable helper and verifies that closing its job terminates it. These checks
do not generate images or establish model quality/performance.

ComfyUI was found on this PC and its portable Python confirmed CUDA support for
the RTX 3060. Live GPU generation and the performance benefit of warm requests
have not been measured by these checks. To check the real behavior, draw twice
within three minutes, then wait three minutes after completion and confirm the
bot-owned ComfyUI process exits. Also check normal chat between drawings and
stop the bot while it is warm. The first drawing after expiry starts cold again.

References:

- Official model/setup guide: https://docs.comfy.org/tutorials/image/qwen/qwen-image-2-1
- Weights: https://huggingface.co/Comfy-Org/Qwen-Image-2.1
- Sampling reference: https://github.com/Comfy-Org/workflow_templates/blob/main/templates/image_qwen_image_2_1_turbo_t2i.json
- Ollama's image-generation removal note: https://github.com/ollama/ollama/releases/tag/v0.32.6
