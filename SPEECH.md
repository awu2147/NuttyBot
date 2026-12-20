# Sermon audio with Kokoro

`/sermon` asks the configured chat model for a verse, then reads that same verse using Kokoro's
`am_fenrir` voice. Its public command response contains the verse, `sermon.gif`,
and a playable `sermon.wav` attachment. Discord still shows who requested it. The
command puts quotation marks around the verse, preserving existing quotes, with
the reference on its own line outside the quotes.

Chat replies that trigger `sermon.gif` also generate `sermon.wav` from the entire
response, including any explanation around the verse. They use the same Fenrir
voice, CPU settings and pitch adjustment. Chat keeps the model's translation labels
and text formatting; the command's quote formatting applies only to `/sermon`.
Other chat replies do not start speech generation.

Speech runs on the CPU with two threads by default. When using local Qwen, its
existing unload-after-reply behavior remains in place. OpenAI mode runs the chat
model remotely. The speech helper loads for one request and exits
after producing its recording; there is no separate speech server to start.
This installation applies a +400-cent pitch shift (four semitones up) with FFmpeg's
Rubber Band filter. Speech duration is preserved. Both synthesis and pitch shifting
run locally on the CPU.

## Installation

Kokoro is installed in an isolated environment at
`C:\Users\andrew\AppData\Local\NuttyBot\Kokoro\.venv`.
The successful Fenrir installation test downloads the model, its configuration,
the voice file and the required English language resources. eSpeak NG is installed
at `C:\Program Files\eSpeak NG`.

Runtime reads the downloaded model and voice files directly from the Hugging Face
cache. It does not check for updates or download missing files. If you change to
another supported `am_` voice, first generate a sample with that voice using the
installation test so its voice file is downloaded. A missing file produces a log
entry and the sermon is posted without audio.

## Configuration

`NuttyBot/speech.local.json` enables this machine's installation. The file is
ignored by Git and copied beside the executable during build and publish. For
another installation, copy `NuttyBot/speech.example.json` to `speech.local.json`
and set its paths and `Enabled` to `true`.

| Setting | Purpose |
| --- | --- |
| `Enabled` | Set to `false` for text/GIF sermons without speech. Missing configuration also disables speech. |
| `PythonExecutable` | Full path to the Kokoro environment's `Scripts\python.exe`. |
| `EspeakLibrary` | Full path to `libespeak-ng.dll`; blank uses the process's existing pronunciation configuration. |
| `CacheDirectory` | Hugging Face `hub` cache directory. Blank uses the Python library's default cache location. |
| `Voice` | An American English male preset; currently `am_fenrir`. |
| `Speed` | Speech rate from `0.5` to `2`; `1` is the original pace. This is not a pitch control. |
| `PitchCents` | Pitch shift from `-1200` to `1200` cents; currently `400`. Positive raises pitch, negative lowers it, and `0` disables the effect. |
| `FfmpegExecutable` | Full path to FFmpeg with Rubber Band support; currently `C:\Users\andrew\AppData\Local\ffmpeg\ffmpeg.exe`. Required when pitch is nonzero. |
| `CpuThreads` | CPU worker limit from `1` to `8`; currently `2`. |
| `TimeoutSeconds` | Maximum time to load, synthesize and pitch-shift speech; currently `120`. |

The bot reloads the configuration next to its executable for each sermon, so
editing that runtime copy applies to the next request. Keep the source copy up to
date as well; subsequent builds/publishes copy it over the runtime copy.

The helper speaks chapter/verse numbers as a reference and removes Markdown from
the spoken text. It leaves the public verse unchanged. Audio is 24 kHz mono,
16-bit PCM WAV, limited to three minutes. This is an audio-file attachment rather
than Discord's separate native voice-message format.

Sermons and Bible chat replies share the existing single generation gate with chat. While speech is
being generated, another request receives the usual busy notice. Cancellation or
a speech timeout terminates the owned helper process and its FFmpeg child. Temporary WAV output is
removed once loaded into memory. Speech failures preserve the text/GIF response
and write the cause to the bot log. The bot requires Attach Files permission.

## Verification

```powershell
dotnet run --project tests/SpeechChecks
```

These checks use a helper fixture to exercise literal JSON input, CPU/offline
and pitch settings, WAV output, bounded diagnostics, rejected outputs, cancellation,
timeouts and temporary-file cleanup. They do not start Kokoro or contact Discord.

To additionally exercise the installed Fenrir model through the C# bridge:

```powershell
dotnet run --project tests/SpeechChecks -- --live
```

Run this from the repository root. The live check uses `NuttyBot/speech.local.json`
and cached files to generate a verse on the CPU; it sends no Discord message.

To check the real pitch effect without running Kokoro, use the installed speech
environment and FFmpeg:

```powershell
& "$env:LOCALAPPDATA\NuttyBot\Kokoro\.venv\Scripts\python.exe" -I tests/SpeechChecks/check_pitch.py "$env:LOCALAPPDATA\ffmpeg\ffmpeg.exe"
```

The five checks measure a known tone at its original pitch and after +/-400 cents,
verify duration is retained, and reject missing FFmpeg or invalid pitch settings.
