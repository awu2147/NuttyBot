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
  "ImageQuality": "low",
  "AllowImageUploads": true,
  "AllowedDiscordUserIds": null,
  "BlockedDiscordUserIds": []
}
```

`MaxOutputTokens` caps the per-request reasoning-plus-answer budget. The actual
request budget follows the task size, with a minimum of 2048 tokens before the
configured cap. The personality prompt still requests short casual replies.
OpenAI requests omit Ollama-only settings and unsupported sampling controls.

Set `OPENAI_API_KEY` in the Windows user environment using a key from the API
organization that received the claimed credits. Under **Restricted → Model capabilities**,
enable **Responses** creation and **Moderations → Request**. The bot does not list models,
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
It sends the key only in the Authorization header to OpenAI's Responses and
Moderations endpoints. Redirects are disabled.
Server authentication messages are not copied into logs because they can contain
key fragments. Application error messages retain only the HTTP status and safe
API error code.

## Protecting a shared bot

The OpenAI account owner remains responsible for API activity. Tell members that
their tagged messages and attachments go to OpenAI for screening and generation.
Only grant AI access to people you trust. The safeguards reduce risk and can
miss harmful content or flag harmless jokes. They apply to OpenAI chat, including
images and /sermon. Local Ollama and non-AI commands are unchanged.

- Edit `GuildIds` in `NuttyBot/OpenAIAllowedGuilds.cs` to choose which servers
  can use OpenAI. Add one line like `123456789012345678, // Server name` using
  the actual Discord server ID. Rebuild and restart the bot. In other servers,
  mentions are ignored before downloading attachments or contacting OpenAI.
  The bot removes its guild /sermon command when registering commands and also
  refuses stale invocations. An allowed user cannot override the server list.
- AllowedDiscordUserIds defaults to null, preserving access for members of allowed servers.
  To restrict access, use an array of numeric Discord user IDs, including your own,
  for example [123456789012345678, 234567890123456789]. An empty array denies everyone.
  BlockedDiscordUserIds takes precedence. Use Discord's Copy User ID, not a display
  name or role ID. These restrictions are checked before any AI or attachment request.
- Set AllowImageUploads to false to prevent attachments from reaching either API.
  ImageGenerationEnabled controls drawing separately. The local filter rejects some
  explicit abuse terms in prompts and filenames, but cannot inspect pixels. Never
  submit known or suspected child sexual abuse material, even for moderation.
- Each user can start six AI requests per rolling minute across all servers and
  channels. Three input or provider policy blocks in ten minutes pause that user's AI
  access for 30 minutes. The console logs the Discord user ID when a pause starts.
  An output moderation flag or service outage does not count against the user.
  Counters and pauses clear on restart. Use BlockedDiscordUserIds for persistent blocks.
- The bot sends a stable hash of the invoking user's Discord ID as safety_identifier
  on generation requests. This helps OpenAI distinguish users. It cannot guarantee
  protection from account or organization restrictions.
- The free OpenAI Moderations endpoint sees the current prompt and, when present,
  the recent user prompts for this conversation. If text passes, each attachment
  is checked separately with its prompt. A block stops generation and the rejected
  request is excluded from history. A subsequent safety check screens the generated
  text and any generated picture before Discord delivery, history or local speech.
  Generation can still cost credits if the output is withheld.
- Moderation is best-effort. Explicit flags and policy blocks stop processing,
  even when another result in the same batch is missing. For a network error,
  HTTP failure, 30-second moderation timeout or unreadable verdict, the bot
  logs a warning and continues with the remaining checks. During an outage,
  unchecked prompts and images can reach generation and unchecked replies can
  reach Discord. These failures do not count as strikes. Local filters, access
  controls, cancellation and the Responses API's own restrictions still apply.

After changing the source configuration, rebuild and restart the bot. The copy
beside the executable is used at runtime.

See [OpenAI safety best practices](https://developers.openai.com/api/docs/guides/safety-best-practices)
and the [moderation guide](https://developers.openai.com/api/docs/guides/moderation).

## Spending and behavior

Configure the key's monthly hard spend limit in API Platform. A $5 limit is a
conservative starting point for testing; adjust it when you know the bot's usage.
Keep Auto Recharge disabled if you intend to use only your available credits.
Platform enforcement can lag, so hard limits are not exact instantaneous ceilings.
The API key limit applies across every application using that key.

The bot sends one request at a time, does not automatically retry HTTP failures,
and reports credit/spend-limit errors clearly. It does not automatically switch
providers after an error. A reference-only Bible reply can use one corrective
request before speech delivery. Each generation is screened separately.
Generation requests count toward API usage. Output-token caps are per request,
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

To verify editing, the following opt-in check sends `NuttyBot/Assets/Summons/472949270857777152/1.png` to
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
