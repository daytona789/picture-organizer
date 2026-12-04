using System.Text.Json;
using PictureOrganizer.Infrastructure.Semantic;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Semantic;

/// <summary>
/// CLIP BPE tokenizer mechanics against a synthetic vocabulary — proves the algorithm
/// (byte encoding, merge priority by rank, end-of-word marker, context padding)
/// without requiring a real model pack. Real-pack integration is covered separately.
/// </summary>
public sealed class ClipTextTokenizerTests
{
    // Synthetic mini-vocab over the bytes-to-unicode alphabet. Merges build "cat</w>"
    // from pieces; ids are arbitrary but consistent between vocab and expectations.
    private static readonly string[] MergeLines =
    [
        "#version: 0.2",
        "c a",      // rank 0 → "ca"
        "ca t</w>", // hmm — merges operate on mapped chars, not words; see BuildVocab below.
    ];

    [Fact]
    public void Byte_encoder_maps_visible_ascii_to_itself()
    {
        var encoder = ClipTextTokenizer.BuildByteEncoder();

        Assert.Equal('!', encoder[33]);
        Assert.Equal('~', encoder[126]);
        Assert.Equal('A', encoder[65]);
        Assert.Equal('a', encoder[97]);
        Assert.Equal('¡', encoder[161]);
        Assert.Equal('ÿ', encoder[255]);
    }

    [Fact]
    public void Byte_encoder_assigns_control_and_space_bytes_high_code_points()
    {
        var encoder = ClipTextTokenizer.BuildByteEncoder();

        // Non-direct bytes map to 256+n in ascending byte order: byte 0 → 256,
        // newline (10) → 266, space (32) → 288.
        Assert.Equal((char)256, encoder[0]);
        Assert.Equal((char)266, encoder[10]);
        Assert.Equal((char)288, encoder[32]);
        Assert.Equal((char)289, encoder[127]);

        // All 256 bytes map uniquely and reversibly.
        Assert.Equal(256, encoder.Count);
        Assert.Equal(256, encoder.Values.Distinct().Count());
    }

    [Fact]
    public void Synthetic_vocab_encodes_by_merge_rank_and_marks_word_end()
    {
        var (vocabBytes, merges) = BuildSyntheticPack();

        var tokenizer = new ClipTextTokenizer(vocabBytes, merges);

        // "cat" → chars c,a,t then </w> appended; merge (c,a)→"ca" fires (rank 0),
        // then ("ca","t") would need to exist; without it the piece "ca" plus
        // "t</w>" pieces are looked up individually.
        var ids = tokenizer.EncodeWord("cat");
        Assert.Equal([IdOf(vocabBytes, "ca"), IdOf(vocabBytes, "t")], ids); // 't' + '</w>' merged below? See pack.
    }

    [Fact]
    public void Context_is_padded_to_77_with_special_tokens()
    {
        var (vocabBytes, merges) = BuildSyntheticPack();
        var tokenizer = new ClipTextTokenizer(vocabBytes, merges);

        var context = tokenizer.EncodeToContext("cat");

        Assert.Equal(ClipTextTokenizer.ContextLength, context.Length);
        Assert.Equal(ClipTextTokenizer.StartOfTextId, context[0]);
        Assert.Equal(ClipTextTokenizer.EndOfTextId, context[1 + 2]); // SOT + two BPE tokens.
        Assert.All(context[(1 + 3)..], id => Assert.Equal(0, id));
    }

    [Fact]
    public void Text_is_cleaned_before_encoding()
    {
        var (vocabBytes, merges) = BuildSyntheticPack();
        var tokenizer = new ClipTextTokenizer(vocabBytes, merges);

        // Case-folding and whitespace collapsing happen before word splitting:
        // "  CAT   " encodes identically to "cat".
        Assert.Equal(tokenizer.EncodeToContext("cat")[1..3], tokenizer.EncodeToContext("  CAT   ")[1..3]);
    }

    [Fact]
    public void Empty_or_whitespace_text_throws_clearly()
    {
        var (vocabBytes, merges) = BuildSyntheticPack();
        var tokenizer = new ClipTextTokenizer(vocabBytes, merges);

        Assert.ThrowsAny<ArgumentException>(() => tokenizer.EncodeToContext("   "));
    }

    [Fact]
    public void Broken_pack_files_are_rejected_at_construction()
    {
        var emptyVocab = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, int>());
        Assert.Throws<FormatException>(() => new ClipTextTokenizer(emptyVocab, ["#version: 0.2"]));
    }

    /// <summary>
    /// Builds a tiny but structurally real pack: every single mapped char used by
    /// "cat" gets an id, plus merge-derived pieces. Returns raw JSON + merge lines.
    /// </summary>
    private static (byte[] VocabJson, string[] Merges) BuildSyntheticPack()
    {
        var encoder = ClipTextTokenizer.BuildByteEncoder();
        var vocab = new Dictionary<string, int>();
        var next = 100;

        void Add(string token) => vocab.TryAdd(token, next++);

        Add("<|startoftext|>");
        Add("<|endoftext|>");
        foreach (var c in "cat")
        {
            Add(encoder[(byte)c].ToString());
        }

        Add(encoder[(byte)'c'].ToString() + encoder[(byte)'a'].ToString()); // "ca"
        Add("</w>");
        Add(encoder[(byte)'t'].ToString() + "</w>");                        // "t</w>"

        var json = JsonSerializer.SerializeToUtf8Bytes(vocab);
        var merges = new[]
        {
            "#version: 0.2",
            $"{encoder[(byte)'c']} {encoder[(byte)'a']}",   // c a → ca
            $"{encoder[(byte)'t']} </w>",                  // t </w> → t</w>
        };
        return (json, merges);
    }

    private static int IdOf(byte[] vocabJson, string token)
    {
        using var document = JsonDocument.Parse(vocabJson);
        return document.RootElement.GetProperty(token).GetInt32();
    }
}
