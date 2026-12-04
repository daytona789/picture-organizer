using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PictureOrganizer.Infrastructure.Semantic;

/// <summary>
/// Byte-level BPE tokenizer for CLIP text encoders, loaded from a model pack's
/// vocab.json + merges.txt (open_clip export layout). Produces the 77-token padded
/// context the transformer expects: SOT + BPE tokens + EOT + zero padding.
/// Pure C# port of the reference algorithm — no Python, no extra package (ADR 0015).
/// </summary>
public sealed partial class ClipTextTokenizer
{
    public const int ContextLength = 77;
    public const int StartOfTextId = 49406;
    public const int EndOfTextId = 49407;

    private const string EndOfWordMarker = "</w>";

    private static readonly string[] SpecialTokens =
    [
        "<|startoftext|>",
        "<|endoftext|>",
    ];

    private readonly Dictionary<string, int> _vocab;

    /// <summary>BPE merge priority: lower rank wins when several merges are possible.</summary>
    private readonly Dictionary<(string Left, string Right), int> _mergeRanks;

    /// <summary>Byte → printable stand-in character (the reference bytes_to_unicode map).</summary>
    private readonly Dictionary<byte, char> _byteEncoder;

    /// <summary>Per-word memoization; real corpora repeat words heavily.</summary>
    private readonly Dictionary<string, List<int>> _cache = new(StringComparer.Ordinal);

    [GeneratedRegex(@"<\|startoftext\|>|<\|endoftext\|>|'s|'t|'re|'ve|'m|'ll|'d|[\p{L}]+|[\p{N}]|[^\s\p{L}\p{N}]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();

    public ClipTextTokenizer(string vocabJsonPath, string mergesTxtPath)
        : this(File.ReadAllBytes(vocabJsonPath), File.ReadAllLines(mergesTxtPath))
    {
    }

    /// <summary>Testable core: raw vocab JSON bytes plus merge lines ("left right", ranked).</summary>
    public ClipTextTokenizer(byte[] vocabJsonBytes, IEnumerable<string> mergeLines)
    {
        _vocab = ParseVocab(vocabJsonBytes);
        _mergeRanks = ParseMerges(mergeLines);
        _byteEncoder = BuildByteEncoder();

        foreach (var special in SpecialTokens)
        {
            if (!_vocab.ContainsKey(special))
            {
                throw new FormatException($"Vocabulary lacks required special token '{special}'.");
            }
        }
    }

    /// <summary>
    /// Encodes text to exactly <see cref="ContextLength"/> ids: SOT, BPE tokens, EOT,
    /// zero padding. Input longer than the context truncates before EOT (reference behavior).
    /// </summary>
    public int[] EncodeToContext(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var ids = new List<int>(ContextLength) { StartOfTextId };
        var cleaned = WhitespacePattern().Replace(text.Trim(), " ").ToLowerInvariant();

        foreach (var match in WordPattern().EnumerateMatches(cleaned))
        {
            if (ids.Count >= ContextLength - 1)
            {
                break;
            }

            var word = cleaned[match.Index..(match.Index + match.Length)];
            if (SpecialTokens.Contains(word, StringComparer.OrdinalIgnoreCase))
            {
                ids.Add(_vocab[word.ToLowerInvariant()]);
                continue;
            }

            foreach (var id in EncodeWord(word))
            {
                if (ids.Count >= ContextLength - 1)
                {
                    break; // Leave room for EOT below.
                }

                ids.Add(id);
            }
        }

        ids.Add(EndOfTextId);

        var context = new int[ContextLength];
        for (var i = 0; i < Math.Min(ids.Count, ContextLength); i++)
        {
            context[i] = ids[i];
        }

        return context;
    }

    /// <summary>Byte-level BPE for one whitespace-free word; returns vocabulary ids.</summary>
    internal List<int> EncodeWord(string word)
    {
        if (_cache.TryGetValue(word, out var cached))
        {
            return cached;
        }

        // Map UTF-8 bytes onto the printable alphabet, marking end-of-word.
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(word))
        {
            sb.Append(_byteEncoder[b]);
        }

        var mapped = sb.ToString() + EndOfWordMarker;
        var symbols = ApplyBpe(mapped);
        var ids = new List<int>(symbols.Count);
        foreach (var symbol in symbols)
        {
            if (_vocab.TryGetValue(symbol, out var id))
            {
                ids.Add(id);
            }

            // Unknown pieces are skipped rather than fatal: real vocab files cover
            // every reachable byte sequence, but hostile input must never throw here.
        }

        _cache[word] = ids;
        return ids;
    }

    /// <summary>Merge loop: repeatedly apply the lowest-rank adjacent pair.</summary>
    private List<string> ApplyBpe(string mappedWord)
    {
        // Reference initialization: one symbol per mapped character, marker included;
        // learned merges rebuild multi-character pieces (including "</w>") themselves.
        var word = new List<string>(mappedWord.Length);
        foreach (var c in mappedWord)
        {
            word.Add(c.ToString());
        }

        while (word.Count > 1)
        {
            (string Left, string Right)? best = null;
            var bestRank = int.MaxValue;
            for (var i = 0; i < word.Count - 1; i++)
            {
                if (_mergeRanks.TryGetValue((word[i], word[i + 1]), out var rank) && rank < bestRank)
                {
                    bestRank = rank;
                    best = (word[i], word[i + 1]);
                }
            }

            if (best is null)
            {
                break; // No further known merges.
            }

            var (first, second) = best.Value;
            var merged = new List<string>(word.Count - 1);
            for (var i = 0; i < word.Count;)
            {
                if (i < word.Count - 1 && word[i] == first && word[i + 1] == second)
                {
                    merged.Add(first + second);
                    i += 2;
                }
                else
                {
                    merged.Add(word[i]);
                    i++;
                }
            }

            word = merged;
        }

        return word;
    }

    /// <summary>The reference bytes_to_unicode table: visible ASCII/Latin-1 pass through,
    /// control and space-like bytes map to code points 256+n in order.</summary>
    internal static Dictionary<byte, char> BuildByteEncoder()
    {
        var directBytes = new List<byte>();
        for (var b = 33; b <= 126; b++)
        {
            directBytes.Add((byte)b);
        }

        for (var b = 161; b <= 172; b++)
        {
            directBytes.Add((byte)b);
        }

        for (var b = 174; b <= 255; b++)
        {
            directBytes.Add((byte)b);
        }

        var encoder = new Dictionary<byte, char>(256);
        foreach (var b in directBytes)
        {
            encoder[b] = (char)b;
        }

        var next = 256;
        for (var b = 0; b < 256; b++)
        {
            if (!encoder.ContainsKey((byte)b))
            {
                encoder[(byte)b] = (char)next++;
            }
        }

        return encoder;
    }

    private static Dictionary<string, int> ParseVocab(byte[] jsonBytes)
    {
        using var document = JsonDocument.Parse(jsonBytes);
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            vocab[property.Name] = property.Value.GetInt32();
        }

        if (vocab.Count == 0)
        {
            throw new FormatException("Vocabulary JSON contains no tokens.");
        }

        return vocab;
    }

    private static Dictionary<(string Left, string Right), int> ParseMerges(IEnumerable<string> lines)
    {
        var ranks = new Dictionary<(string, string), int>();
        var rank = 0;
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r', '\n');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue; // "#version:" header or blank line.
            }

            var parts = line.Split(' ');
            if (parts.Length != 2)
            {
                continue; // Tolerate stray formatting; strictness belongs to validation tests.
            }

            ranks[(parts[0], parts[1])] = rank++;
        }

        if (ranks.Count == 0)
        {
            throw new FormatException("Merge rules contain no usable pairs.");
        }

        return ranks;
    }
}
