# Nutty Bot with OpenAI

Nutty Bot can use the OpenAI Responses API for mention chat, creative writing,
image generation/editing, image understanding,
and `/sermon`. The bot keeps its
Casino Cat personality and per-user conversation history. Existing image/GIF
attachments and Fenrir speech continue to run locally.

## Configuration

`NuttyBot/chat.local.json` selects the provider and is copied beside the bot
executable during build/publish. Restart the bot after editing it. This local
file is ignored by Git. Use `chat.example.json` as a starting point on another PC.

```json
{
  "Provider": "OpenAI",
  "Model": "gpt-6.2-sol",
  "ReasoningEffort": "low",
  "MaxOutputTokens": 4096,
  "ImageGenerationEnabled": true,
  "ImageModel": "gpt-image-2.5-flare",
  "ImageQuality": "low"
}
```

`MaxOutputTokens` caps the per-request reasoning-plus-answer budget. The actual
request budget follows the task size, with a minimum of 2048 tokens before the
configured cap. The personality prompt still requests short casual replies.
OpenAI requests omit Ollama-only settings and unsupported sampling controls.

Set `OPENAI_API_KEY` in the Windows user environment using a key from the API
organization that received the claimed credits. A restricted key needs permission
to create Responses under Model capabilities. The bot does not list models,
manage billing, upload files, or use administrative endpoints.

Enter the key locally in PowerShell; this prompts with masked input and keeps the
secret out of the command history and repository:

```powershell
$nuttySecret = Read-Host "OpenAI API key" -AsSecureString
try {
    $nuttyCredential = [PSCredential]::new("unused", $nuttySecret)
    [Environment]::SetEnvironmentVariable(
        "OPENAI_API_KEY", $nuttyCredential.GetNetworkCredential().Password, "User"
    )
} finally {
    $nuttyCredential = $null
    $nuttySecret.Dispose()
}
```

Restart Visual Studio or the terminal that launches the bot so the process inherits
the saved key. On startup, the bot logs the provider and model, never the key.
It sends the key only in the Authorization header to `https://api.openai.com/v1/responses`.
Server authentication messages are not copied into logs because they can contain
key fragments. Application error messages retain only the HTTP status and safe
API error code.

## Spending and behavior

Configure the key's monthly hard spend limit in API Platform. A $5 limit is a
conservative starting point for testing; adjust it when you know the bot's usage.
Keep Auto Recharge disabled if you intend to use only your available credits.
Platform enforcement can lag, so hard limits are not exact instantaneous ceilings.
The API key limit applies across every application using that key.

The bot sends one request at a time, does not automatically retry HTTP failures,
and reports credit/spend-limit errors clearly. It does not automatically switch
providers after an error. A reference-only Bible reply can use one corrective
request before speech delivery.
These requests all count toward API usage. Output-token caps are per request,
not monthly budget enforcement.

Requests set `store: false`. The bot sends the configured personality, the current
message and its bounded in-memory history to OpenAI. This does not connect the bot
to personal ChatGPT conversations. OpenAI's API data policies still apply.

To use local Qwen again, set `Provider` to `Ollama` and restart. With no
`chat.local.json`, the default remains Ollama. OpenAI mode does not start Ollama
or use its unload endpoint. Kokoro speech still uses the CPU locally.

## Drawing and attached images

Mention the bot with an explicit request, for example:

- `@Casino Cat draw Casino Cat preaching in a cathedral`
- `@Casino Cat generate an image of a robot tending a garden`
- Attach a picture and say `@Casino Cat make the cat wear a wizard hat`
- Attach a picture and say `@Casino Cat recreate this scene but make it even more epic`
- Attach a picture and say `@Casino Cat enhance this image`
- Attach a picture and say `@Casino Cat what's in this image?` for a text answer

The Responses API exposes only the built-in `image_generation` tool on drawing
requests, with at most one tool invocation. Sol handles the request; the selected
GPT Image model renders it. Ordinary chat and scripture requests do
not offer the image generation tool. If the subject is unclear, the model can ask
for clarification instead of drawing. Explicit edits of attached pictures use
the same tool with automatic generate/edit selection.
Reference requests also recognize recreating, enhancing, improving, upscaling,
sharpening and retouching. Enhancement uses the image model at the configured
1024x1024 output size; it is not a separate high-resolution upscaler.

Defaults are one 1024x1024 PNG, low quality, and a five-minute image-request timeout
(text requests keep two minutes). `ImageQuality` can be `low`, `medium`, or `high`.
Image usage costs are additional to Sol's text usage, and image rendering is not
limited by the text `MaxOutputTokens` budget. The configured API key spend limit
still applies. Failed generations or Discord uploads never trigger automatic
regeneration. No ComfyUI installation, local image model or local GPU is used.

`ImageGenerationEnabled: false` disables generation/editing after restarting the
bot, while keeping text chat and image understanding available with OpenAI.
Image generation is enabled by default for existing OpenAI configurations that
omit these fields. Ollama mode does not support image generation or image input.

Up to two PNG, JPEG or WebP attachments, each at most 8 MiB, are accepted in the
tagged message. GIF image inputs aren't supported. Upload them directly to Discord;
URLs pasted into message text are not downloaded. Downloads are restricted to
Discord attachment CDN hosts, have byte/time limits, and never carry the API key.
The image bytes and current prompt are sent to OpenAI, with a hashed user safety
identifier. The bot doesn't upload them to the Files API or save them to disk.

Generated PNGs up to 8 MiB are uploaded directly in the reply as `nuttybot.png`.
The bot needs **Attach Files** permission. Generated and input pixels are not
retained in conversation history. Reattach an image in the current tagged message
for another edit or visual question; replying to an older image alone doesn't
load it. The model may use text descriptions from prior turns, but it cannot
access older image pixels automatically.

Some API organizations need verification or image-model access before generation
works. Errors keep the bot's API credentials private and don't switch providers.
Image-tool failures log a specific failure reason, status, safe error code and
OpenAI request ID when available. Failed or unfinished tool calls and missing image
data are distinguished from successful image output. Moderation blocks have a
separate user-facing message. Raw server messages, prompts and image bytes aren't
copied to the error log. Failures do not trigger a second paid image request.

## Checks

```powershell
dotnet run --project tests/OllamaChatChecks
```

The default checks use fake HTTP handlers and spend no credits. They cover both
providers, including text-only requests without external lookup tools,
request budgets, key handling, billing errors, missing credentials, refusals,
and rejection of incomplete responses, plus the existing chat/Bible behavior.
Image checks also exercise explicit request routing, reference/vision input,
image-only replies, refusals, attachment limits, cancellation, and invalid outputs.

To make one small real request and verify the saved key/model from the repository
root (this can use API credits):

```powershell
dotnet run --project tests/OllamaChatChecks -- --live-openai
```

The opt-in check can read the key from the current process or saved Windows user
environment, and sends no Discord message. The running bot reads its process
environment only, so its launcher needs the restart described above.

To generate exactly one small test image using real API credits (no Discord
message, and no file saved):

```powershell
dotnet run --project tests/OllamaChatChecks -- --live-openai-image
```

To verify editing, the following opt-in check sends `NuttyBot/Assets/1.png` to
OpenAI and requests a wizard hat on the cat. It uses real API credits and sends
no Discord message:

```powershell
dotnet run --project tests/OllamaChatChecks -- --live-openai-edit
```

API setup and credit grants:
- https://developers.openai.com/api/docs/quickstart
- https://developers.openai.com/api/docs/guides/chatgpt-api-credits
- https://developers.openai.com/api/docs/guides/spend-limits
- https://developers.openai.com/api/docs/guides/tools-image-generation
