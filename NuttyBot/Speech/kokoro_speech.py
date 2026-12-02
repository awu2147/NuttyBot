"""One CPU-only speech request. Text arrives as JSON on stdin, never as code."""
import json
import io
import os
import re
import subprocess
import sys


def write_audio(audio, output_file, request):
    """Apply an optional pitch shift while retaining Kokoro's speech duration."""
    import soundfile as sf

    cents = float(request.get("pitch_cents", 0))
    if not -1200 <= cents <= 1200:
        raise ValueError("Pitch must be between -1200 and +1200 cents")
    if cents == 0:
        sf.write(output_file, audio, 24000, subtype="PCM_16")
        return

    ffmpeg = request.get("ffmpeg_executable", "")
    if not os.path.isabs(ffmpeg) or not os.path.isfile(ffmpeg):
        raise FileNotFoundError("Configure an FFmpeg executable with Rubber Band support")
    source = io.BytesIO()
    sf.write(source, audio, 24000, format="WAV", subtype="PCM_16")
    ratio = 2 ** (cents / 1200)
    result = subprocess.run(
        [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-n",
         "-i", "pipe:0", "-af", f"rubberband=tempo=1:pitch={ratio:.12g}",
         "-ar", "24000", "-ac", "1", "-c:a", "pcm_s16le", output_file],
        input=source.getvalue(), stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
        check=False,
    )
    if result.returncode != 0:
        detail = result.stderr.decode("utf-8", errors="replace")[-2048:]
        raise RuntimeError(f"FFmpeg pitch shifting failed: {detail}")


def main():
    request = json.loads(sys.stdin.buffer.read().decode("utf-8"))
    text = request["text"]
    if not isinstance(text, str) or not text.strip() or len(text) > 8000:
        raise ValueError("Expected 1-8,000 characters of speech text")
    voice = request["voice"]
    if not isinstance(voice, str) or not re.fullmatch(r"am_[a-z]+", voice):
        raise ValueError("Expected an American English male Kokoro voice")
    speed = float(request["speed"])
    threads = int(request["cpu_threads"])
    if not 0.5 <= speed <= 2 or not 1 <= threads <= 8:
        raise ValueError("Speech settings out of range")

    os.environ["CUDA_VISIBLE_DEVICES"] = "-1"
    import torch
    import numpy as np
    from kokoro import KPipeline
    from kokoro.model import KModel
    from huggingface_hub import try_to_load_from_cache

    torch.set_num_threads(threads)
    torch.set_num_interop_threads(1)
    # Formatting and references should sound like speech, not Markdown or a time.
    text = re.sub(r"[*_`#]", "", text)
    text = re.sub(r"\b(\d{1,3}):(\d{1,3})\b", r"chapter \1, verse \2", text)
    repo = "hexgrad/Kokoro-82M"
    cache_directory = request.get("cache_directory") or None

    def cached_file(name):
        path = try_to_load_from_cache(repo, name, cache_dir=cache_directory)
        if not isinstance(path, str) or not os.path.isfile(path):
            raise FileNotFoundError(
                f"Kokoro file {name} is not cached. Run the Fenrir installation test first."
            )
        return path

    # Supplying explicit cached files avoids all model/voice download requests.
    model = KModel(repo_id=repo, config=cached_file("config.json"),
                   model=cached_file("kokoro-v1_0.pth")).to("cpu").eval()
    pipeline = KPipeline(lang_code="a", repo_id=repo, model=model, device="cpu")
    voice_file = cached_file(f"voices/{voice}.pt")
    chunks = []
    samples = 0
    for _, _, audio in pipeline(text, voice=voice_file, speed=speed):
        chunk = audio.detach().cpu().numpy()
        if not np.isfinite(chunk).all():
            raise ValueError("Kokoro generated invalid audio")
        samples += chunk.size
        if samples > 24000 * 180:
            raise ValueError("Speech exceeds the three-minute audio limit")
        chunks.append(chunk)
    if not chunks or samples == 0:
        raise ValueError("Kokoro returned no audio")
    write_audio(np.concatenate(chunks), sys.argv[1], request)


if __name__ == "__main__":
    main()
