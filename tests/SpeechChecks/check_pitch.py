"""Verify the actual pitch-processing function with local FFmpeg, without Kokoro."""
import importlib.util
from pathlib import Path
import sys
import tempfile

import numpy as np
import soundfile as sf

script = Path(__file__).resolve().parents[2] / "NuttyBot" / "Speech" / "kokoro_speech.py"
spec = importlib.util.spec_from_file_location("kokoro_speech", script)
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
ffmpeg = str(Path(sys.argv[1]).resolve())

with tempfile.TemporaryDirectory(prefix="nutty-pitch-check-") as directory:
    root = Path(directory).resolve()
    assert root.parent == Path(tempfile.gettempdir()).resolve()
    rate = 24000
    source = (0.3 * np.sin(2 * np.pi * 440 * np.arange(rate * 2) / rate)).astype(np.float32)
    for cents in (0, 400, -400):
        output = root / f"pitch-{cents}.wav"
        helper.write_audio(source, str(output), {"pitch_cents": cents, "ffmpeg_executable": ffmpeg})
        audio, actual_rate = sf.read(output)
        assert actual_rate == rate and abs(len(audio) - len(source)) <= rate * 0.05
        assert np.isfinite(audio).all() and np.max(np.abs(audio)) > 0.05
        middle = audio[rate // 4: -rate // 4]
        spectrum = np.abs(np.fft.rfft(middle * np.hanning(len(middle))))
        frequency = np.argmax(spectrum) * rate / len(middle)
        expected = 440 * 2 ** (cents / 1200)
        assert abs(frequency - expected) < 2, (cents, frequency, expected)
        if cents == 0:
            assert np.max(np.abs(audio - source)) < 0.00004
        print(f"PASS: {cents:+} cents produces {frequency:.1f} Hz, retaining the two-second duration")
    try:
        helper.write_audio(source, str(root / "missing.wav"), {"pitch_cents": 400, "ffmpeg_executable": "missing.exe"})
    except FileNotFoundError:
        print("PASS: Missing FFmpeg produces an explicit failure")
    else:
        raise AssertionError("Missing FFmpeg must not silently return unpitched audio")
    try:
        helper.write_audio(source, str(root / "invalid.wav"), {"pitch_cents": float("nan")})
    except ValueError:
        print("PASS: Invalid pitch cannot reach FFmpeg")
    else:
        raise AssertionError("Invalid pitch must fail")
print("All 5 pitch checks passed using local FFmpeg. No model or Discord connection was used.")
