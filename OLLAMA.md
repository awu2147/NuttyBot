# Local chat with Ollama

Install Ollama and download the model once:

```powershell
ollama pull qwen3:8b
```

Keep the Ollama background application running, then start Nutty Bot as usual
with `DISCORD_BOT_TOKEN` configured. Mention the bot's user directly in a server
message, for example `@Nutty Bot hello`. The bot needs View Channel, Send Messages
and Send Messages in Threads when used in a thread. No privileged Message Content
intent is needed for direct mentions.

The bot calls Ollama at `http://127.0.0.1:11434`. There is no API key, cloud model,
automatic model download, or public Ollama endpoint in this integration. The
Fortnite shop tool additionally makes an outbound HTTPS request to Fortnite-API.

## GPU memory and shutdown

- Starting the bot does not load Qwen. A mention with text loads it on demand.
- Every generation sets `keep_alive: 0`, releasing Qwen after the reply. The next
  reply needs to load it again, so this trades latency for lower idle GPU usage.
- The bot processes one AI reply at a time, with a 4,096-token context and up to
  256 generated tokens per ordinary model request (1,024 for creative writing).
  It tells additional callers to try again rather than
  building up a queue.
- Ctrl+C requests a graceful shutdown, cancels the bot's in-flight request and
  attempts an explicit model unload with a separate 10-second timeout.
- A forced kill, debugger Stop or power loss cannot run graceful cleanup. The
  per-request `keep_alive: 0` still asks Ollama to unload when the active request
  finishes or is cancelled; immediate unloading after a forced kill is not
  guaranteed. Ollama must remain responsive to release the model.
- Ollama's background server can stay running while the model is unloaded.
  Other apps or a terminal chat can also load Qwen independently of Nutty Bot.

After testing in a terminal, unload the model manually if needed:

```powershell
ollama stop qwen3:8b
ollama ps
```

`ollama ps` shows loaded models. An empty list means no model is loaded. The
downloaded files stay on disk and are reused next time.

## Troubleshooting model timeouts

Chat requests have a two-minute timeout covering both model loading and reply
generation. A timeout now gets a distinct Discord message and console log;
Ollama HTTP errors retain their status and a bounded server error message in the
console. Caller/shutdown cancellation still posts no error. Increasing the
timeout does not resolve GPU contention or a stuck model runner.

On 2026-11-21, Ollama's logs showed successful requests around 10:45, then model
loading/warm-up stalls ending in HTTP 499 after exactly two minutes around 13:29,
14:23 and 14:27. `qwen3:8b` was installed, and Ollama was receiving `/api/chat`
requests. The GPU was observed near full VRAM usage and 99–100% utilisation while
Enshrouded was running. This makes GPU contention a leading explanation, not a
confirmed CUDA allocation failure: the failing load logs initially reported
enough free VRAM and contained no explicit out-of-memory error.

To isolate the cause, close the game and other GPU workloads, restart Ollama,
then run `ollama run qwen3:8b "Reply with hello"`. If that succeeds, send the bot
a mention and use `ollama stop qwen3:8b` after a terminal test to release the
model. If it still stalls with an idle GPU, investigate the Ollama runner/driver
instead of changing Discord permissions or downloading the same model again.
Live loopback API verification from the development session was blocked by its
socket permissions, so this diagnosis uses the actual Ollama logs and GPU state.

## Conversation behavior

Nutty Bot is a mischievous, comically evil cat with a gambling problem, but these
traits stay in the background. Most everyday replies should be a few words or
one short line, with naturally varied length and occasional longer answers when
needed. The tone is casual, dry, and playful; most replies should not mention
cats, tuna, or gambling. Bare mentions pick from several short greetings.

The bot replies only to human-authored server messages mentioning its user.
Mentions in generated output do not send notifications. Individual text messages
are capped at 1,900 characters; longer replies are split at line/word boundaries.
Incoming prompts are capped at 2,000 characters.

Short conversation histories are kept separately for each user in each channel.
Each history holds at most four exchanges and 4,000 characters, expires after
15 minutes of inactivity, and is lost when the bot restarts. At most 100 histories
are retained. Only these tagged exchanges are supplied to the model; the bot does
not fetch surrounding channel messages. Edit `Instructions` in `MentionChat.cs`
to change its personality.

## Poems and song lyrics

Ask for an original piece with a subject and any tone, form, genre or length:

- `@Nutty Bot write a short poem about finding yourself`
- `@Nutty Bot write a melancholic synthwave song about an empty city at night`
- `@Nutty Bot make me a haiku about rain`

Explicit writing requests get a 1,024-token output budget and slightly more
creative sampling, while everyday chat retains its short-reply settings. Poems
default to 8-16 lines; songs default to short verses, a chorus and a bridge.
The user's requested structure or length takes priority. No new model or
training is required. This writes poems and lyrics as text, not sung audio.

The instructions let the requested piece override the usual sarcastic cat
persona, so unrelated cat/gambling references do not get inserted. Long works
are split across Discord replies instead of being cut off at 1,900 characters.
There is still a finite generation budget, so very long requests can reach it.

Follow-up revisions such as `make it sadder`, `shorten it`, or `another version`
retain writing mode while the earlier request remains in conversation history.
Conversational requests such as `can we get a poem about ...` and `could I have
a song about ...` also activate writing mode. Writing and revision requests use
text-only generation: the Fortnite shop tool is not offered, even if the earlier
conversation concerned the shop. The writing instructions explicitly override
historical tool summaries and widget-delivery instructions.
New unrelated messages return to ordinary chat. An oversized piece is shortened
only in the stored history, retaining its beginning and ending with an explicit
marker, so revisions of very long pieces may lack some middle lines.

## Fortnite item shop

Tag the bot with a question such as:

- `@Nutty Bot what's in the Fortnite shop right now?`
- `@Nutty Bot is Peely in the Fortnite shop?`
- `@Nutty Bot show me the emotes in the Fortnite shop`

Qwen can request the fixed `get_fortnite_shop` tool. C# fetches
`https://fortnite-api.com/v2/shop?language=en`; no API key or additional model
download is required. Normal chat does not fetch the shop, and no general web
browsing or arbitrary URL/tool execution is enabled.

The tool optionally accepts a literal search for an item name, included bundle
item, section name, or item type. Skin/skins searches map to outfits. A search
is a simple case-insensitive match, not fuzzy matching. The API supplies the
current snapshot, not past or future rotations.

Broad requests show the newest batch of offers, selected using the latest
`inDate` (added-to-shop timestamp) reported by the API. This means the latest
shop additions, including returning items, rather than newly released cosmetics.
Specific item/section/type searches still check the entire current shop.

The reply is a single static embed showing up to 12 offers, V-Bucks prices, bundle
contents, API shop date and fetch time in UTC. If space runs out, it explicitly
shows how many offers are displayed and links to the shop for the rest. Repeated offer IDs are deduplicated;
included items keep their bundle's price rather than being presented as separately
purchasable at that price. The model writes a short caption, while C# formats the
actual listing directly from the API response. Shop data is kept out of the model
context except for a compact dated summary.

The bot needs **Embed Links** in the channel, in addition to its existing message
permissions. There are no Previous/Next controls or pagination sessions. The
Open shop URL button leads directly to Epic's shop page and does not send a bot
interaction. Buttons on older widgets are acknowledged immediately and retire
the old view; already expired interactions fall back to editing the bot's message
through REST. Ask again to obtain the latest static widget.

Successful API responses are cached for up to 60 seconds, with a refresh across
UTC midnight. Failed requests never silently fall back to an expired cache. If
the API reports an older shop date, the panel explicitly labels it as an older
snapshot. If addition timestamps are missing entirely, it labels the preview as
current offers rather than claiming they are the newest additions. Missing prices are labelled unavailable. A failed lookup produces a
short error instead of an invented shop; a failed model caption still leaves the
verified listing available.

A shop request normally makes two local model calls: tool selection and the
short caption after the lookup. Both retain `keep_alive: 0`, so Qwen unloads after
each call. The web request does not require GPU inference.

## Bible verses and /sermon

When a chat reply quotes or paraphrases a Bible verse, the bot attaches
`NuttyBot/Assets/sermon.gif` to the reply. Qwen identifies scripture in its actual
answer, so indirect requests and follow-ups can trigger the picture too. Its
private delivery marker is removed before posting or saving conversation history.
When Kokoro speech is enabled, these chat replies also attach an audio reading of
the complete response, using the same voice and pitch settings as `/sermon`.
Common quotation/reference formats also work when Qwen omits the marker. General
Bible discussion, references alone, and ordinary poems do not need the picture.
This detection depends on the model and formatting; it is not infallible.

Bible verse requests use factual scripture instructions rather than the poetry
instructions for an original "verse." They explicitly request the full quotation.
If Qwen returns only a reference (even with a translation label and an incorrect
delivery marker), the bot requests the missing verse text once before generating
audio or attaching the GIF. If the retry still contains only a reference, it sends
a short failure message without media. Explicit requests for just references are
respected and do not generate media.

`/sermon` has no arguments. It publicly acknowledges the command, asks local
`qwen3:8b` for a single King James Version verse, then updates that command response
with the verse and picture. Discord shows who invoked `/sermon` above the response.
With Kokoro enabled, it also attaches an audio reading of the same verse using
the Fenrir voice on the CPU. See [SPEECH.md](SPEECH.md) for configuration and checks.
The reference and verse are shown without a `(KJV)` label, while retaining King
James Version wording. Inline or standalone labels from Qwen are removed before posting.
The command puts quotes around the verse when they are missing; existing outer
quotes are preserved and the reference stays outside the quotes. Chat replies
retain their model-chosen translation labels and quotation style.
Errors and busy notices also appear in the public command response. Restart a
rebuilt bot to apply changes or register the command.

For variety, the bot randomly chooses one of the 66 Bible books, avoiding the
previous successful selection; Qwen supplies the verse and reference. No verse
texts are hardcoded. Model output is not verified against a Bible database, so
exact wording and references can still be wrong. A missing or incorrect book
reference produces an error rather than posting an unreferenced sermon.

Sermons use the same generation gate and model unloading settings as chat. They
do not start image generation, call Fortnite-API, or enter anyone's chat history.
The existing image is attached from disk. The bot needs **Attach Files** in the
channel; if the image is missing or attachment permission is denied, it posts the
text and logs the issue. You can replace `sermon.gif` without restarting; development
builds use the project's Assets folder, and deployed builds use Assets beside
the executable. Assets are copied during build and publish.

## Optional image generation

Drawing requests can use a separate local ComfyUI runtime with Qwen-Image-2.1
Turbo. It is disabled until installed/configured; see [IMAGE_GENERATION.md](IMAGE_GENERATION.md).
The image model is downloaded separately from Ollama. Chat and drawing share one
generation gate, and the chat model unloads before the image runtime starts.
ComfyUI stays warm for three minutes after drawing (configurable with
`IdleTimeoutSeconds`) and stops on bot shutdown. Normal chat first releases its
GPU models while keeping the process warm when possible.

## Verification

```powershell
dotnet build NuttyBot.slnx
dotnet run --project tests/OllamaChatChecks
```

The checks use fake HTTP handlers to verify request settings, unloading, tool
selection and result handoff, shop parsing and filtering, latest-batch selection,
bounded static previews, cache
expiry/UTC reset, cancellation and error handling. They do not connect to Discord,
Ollama or Fortnite-API.
They also cover writing-request/revision selection, generation settings, complete
text delivery across Discord message boundaries, and bounded writing history.
Bible checks cover direct/indirect replies, delivery-marker removal, quotation
fallbacks, non-verse replies, varying sermon book selection, and rejected model
responses. These use mocked Qwen replies, not a live model or a Bible database.
To test the real setup, tag the running bot, wait for its reply, and check
`ollama ps` again. Qwen should unload after each reply. Stop the bot with Ctrl+C
to exercise graceful shutdown.

For a live shop check, ask the running bot for the current Fortnite shop and
compare its panel against the API response or Epic's shop. Confirm there are no
Next/Previous buttons, try an item search, and confirm the original slots buttons
still work.
