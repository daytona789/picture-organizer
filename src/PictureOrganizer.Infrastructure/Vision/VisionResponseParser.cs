using System.Text.Json;

namespace PictureOrganizer.Infrastructure.Vision;

/// <summary>
/// Defensive parser for the strict-JSON contract we ask vision models for:
/// {"caption": "...", "tags": ["...", ...]}. Models misbehave — they wrap JSON in
/// code fences, prepend prose, emit wrong types, or hallucinate dozens of tags — so
/// parsing tolerates formatting while enforcing the schema. Internal + static for tests.
/// </summary>
internal static class VisionResponseParser
{
    /// <summary>Hard cap on accepted tag suggestions; anything beyond is dropped.</summary>
    public const int MaxTags = 12;
    private const int MaxCaptionLength = 600;

    public static bool TryParse(string raw, out string caption, out List<string> tags)
    {
        caption = string.Empty;
        tags = [];
        var json = ExtractJsonObject(raw);

        if (json is null)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("caption", out var captionElement)
                || captionElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            caption = (captionElement.GetString() ?? string.Empty).Trim();
            if (caption.Length > MaxCaptionLength)
            {
                caption = caption[..MaxCaptionLength].TrimEnd();
            }

            if (caption.Length == 0)
            {
                return false;
            }

            if (!root.TryGetProperty("tags", out var tagsElement) || tagsElement.ValueKind != JsonValueKind.Array)
            {
                return true; // Caption-only responses are still usable.
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in tagsElement.EnumerateArray())
            {
                if (tags.Count >= MaxTags)
                {
                    break;
                }

                if (item.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var tag = (item.GetString() ?? string.Empty).Trim();
                if (tag.Length == 0 || tag.Length > 60 || !seen.Add(tag))
                {
                    continue;
                }

                tags.Add(tag);
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Pulls the first balanced {...} block out of surrounding prose or fences.</summary>
    internal static string? ExtractJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var start = raw.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = start; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (ch)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    if (depth == 0)
                    {
                        return raw[start..(i + 1)];
                    }

                    break;
            }
        }

        return null;
    }
}
