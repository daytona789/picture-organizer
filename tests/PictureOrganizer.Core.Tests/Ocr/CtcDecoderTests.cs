using PictureOrganizer.Core.Ocr;
using Xunit;

namespace PictureOrganizer.Core.Tests.Ocr;

public sealed class CtcDecoderTests
{
    private static readonly string[] TestVocab = ["a", "b", "c", "d", "e"]; // indices 0..4 in vocab map to token ids 1..5

    [Fact]
    public void Empty_or_zero_timesteps_returns_empty_string()
    {
        var (text, conf) = CtcDecoder.Decode([], 0, 6, TestVocab);
        Assert.Equal(string.Empty, text);
        Assert.Equal(0f, conf);
    }

    [Fact]
    public void Blank_tokens_are_stripped()
    {
        // 3 time steps, 6 vocab size (0 is blank, 1='a', 2='b', 3='c', 4='d', 5='e')
        // t0: blank (0), t1: 'a' (1), t2: blank (0)
        var probs = new float[3 * 6];
        probs[0 * 6 + 0] = 0.9f; // t0: 0
        probs[1 * 6 + 1] = 0.95f; // t1: 1 ('a')
        probs[2 * 6 + 0] = 0.85f; // t2: 0

        var (text, conf) = CtcDecoder.Decode(probs, 3, 6, TestVocab);
        Assert.Equal("a", text);
        Assert.Equal(0.95f, conf);
    }

    [Fact]
    public void Consecutive_duplicate_tokens_are_collapsed()
    {
        // t0: 'a' (1), t1: 'a' (1), t2: 'b' (2), t3: 'b' (2) -> "ab"
        var probs = new float[4 * 6];
        probs[0 * 6 + 1] = 0.9f;
        probs[1 * 6 + 1] = 0.8f;
        probs[2 * 6 + 2] = 0.95f;
        probs[3 * 6 + 2] = 0.85f;

        var (text, conf) = CtcDecoder.Decode(probs, 4, 6, TestVocab);
        Assert.Equal("ab", text);
        Assert.Equal((0.9f + 0.95f) / 2f, conf, precision: 4);
    }

    [Fact]
    public void Duplicates_separated_by_blank_are_preserved()
    {
        // t0: 'a' (1), t1: blank (0), t2: 'a' (1) -> "aa"
        var probs = new float[3 * 6];
        probs[0 * 6 + 1] = 0.9f;
        probs[1 * 6 + 0] = 0.7f;
        probs[2 * 6 + 1] = 0.95f;

        var (text, conf) = CtcDecoder.Decode(probs, 3, 6, TestVocab);
        Assert.Equal("aa", text);
        Assert.Equal((0.9f + 0.95f) / 2f, conf, precision: 4);
    }

    [Fact]
    public void Buffer_too_small_throws_argument_exception()
    {
        var small = new float[5];
        Assert.Throws<ArgumentException>(() => CtcDecoder.Decode(small, 2, 4, TestVocab));
    }
}
