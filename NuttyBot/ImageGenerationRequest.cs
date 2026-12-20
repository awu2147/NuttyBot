using System.Text.RegularExpressions;

namespace NuttyBot;

internal static class ImageGenerationRequest
{
    private static readonly Regex Request = new(
        @"^\s*(?:(?:hey|hi)[,!.]?\s+)?(?:please\s+)?(?:(?:(?:can|could|would|will)\s+you|i\s+(?:want|would\s+like)(?:\s+you)?\s+to)\s+)?(?:please\s+)?(?:draw|sketch|paint|illustrate|render|doodle)\b\s+\S|" +
        @"^\s*(?:(?:hey|hi)[,!.]?\s+)?(?:please\s+)?(?:(?:(?:can|could|would|will)\s+you|i\s+(?:want|would\s+like)(?:\s+you)?\s+to)\s+)?(?:please\s+)?(?:generate|create|make|send|show)\s+(?:(?:me|us)\s+)?(?:(?:a|an|some|the)\s+)?(?:\w+[ -]){0,3}(?:image|picture|photo|drawing|illustration|painting|artwork|portrait|logo|wallpaper|meme|pixel\s+art)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ReferenceEdit = new(
        @"^\s*(?:please\s+)?(?:(?:(?:can|could|would|will)\s+you|i\s+(?:want|would\s+like)(?:\s+you)?\s+to)\s+)?(?:please\s+)?" +
        @"(?:edit|redraw|restyle|reimagine|re-?create|enhance|improve|upscale|sharpen|retouch|restore|remaster|refine|polish|denoise|deblur|brighten|darken|recolou?r|colou?ri[sz]e|styli[sz]e|modify|transform|turn|change|replace|remove|add|put|make)\b(?:\s+\S|[.!?]*\s*$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsRequested(IReadOnlyList<ChatMessage> messages)
    {
        var latest = messages.LastOrDefault(message => message.Role == "user");
        return latest is not null && (Request.IsMatch(latest.Content) ||
            latest.InputImages is { Count: > 0 } && ReferenceEdit.IsMatch(latest.Content));
    }
}
