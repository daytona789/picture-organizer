using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

public sealed class VisionResponseParserTests
{
    [Fact]
    public void Parses_clean_json()
    {
        var ok = VisionResponseParser.TryParse(
            "{\"caption\":\"A dog runs on the beach.\",\"tags\":[\"dog\",\"beach\",\"waves\"]}",
            out var caption,
            out var tags);

        Assert.True(ok);
        Assert.Equal("A dog runs on the beach.", caption);
        Assert.Equal(["dog", "beach", "waves"], tags);
    }

    [Fact]
    public void Parses_json_wrapped_in_code_fences_and_prose()
    {
        const string raw = "```json\nHere you go!\n{\"caption\":\"Sunset over mountains.\",\"tags\":[\"sunset\"]}\n```\nHope that helps.";
        var ok = VisionResponseParser.TryParse(raw, out var caption, out var tags);

        Assert.True(ok);
        Assert.Equal("Sunset over mountains.", caption);
        Assert.Equal(["sunset"], tags);
    }

    [Fact]
    public void Caption_is_required_and_non_empty()
    {
        Assert.False(VisionResponseParser.TryParse("{\"tags\":[]}", out _, out _));
        Assert.False(VisionResponseParser.TryParse("{\"caption\":\"   \"}", out _, out _));
        Assert.False(VisionResponseParser.TryParse("no json at all here", out _, out _));
        Assert.False(VisionResponseParser.TryParse("", out _, out _));
    }

    [Fact]
    public void Wrong_tag_types_are_skipped_but_valid_ones_kept()
    {
        var ok = VisionResponseParser.TryParse(
            "{\"caption\":\"x\",\"tags\":[\"good\",42,null,\"\",\"also good\"]}",
            out _,
            out var tags);

        Assert.True(ok);
        Assert.Equal(["good", "also good"], tags);
    }

    [Fact]
    public void Tag_list_is_capped()
    {
        var tagsJson = string.Join(",", Enumerable.Range(1, 30).Select(i => $"\"tag{i}\""));
        var ok = VisionResponseParser.TryParse(
            $"{{\"caption\":\"x\",\"tags\":[{tagsJson}]}}",
            out _,
            out var tags);

        Assert.True(ok);
        Assert.Equal(VisionResponseParser.MaxTags, tags.Count);
        Assert.Equal("tag1", tags[0]);
    }

    [Theory]
    [InlineData("{\"a\":{\"b\":\"}\"},\"c\":1}", "{\"a\":{\"b\":\"}\"},\"c\":1}")]
    [InlineData("prefix {\"k\":\"val\"} suffix", "{\"k\":\"val\"}")]
    public void Extract_handles_nested_braces_and_braces_in_strings(string raw, string expected) =>
        Assert.Equal(expected, VisionResponseParser.ExtractJsonObject(raw));

    [Fact]
    public void Unclosed_object_returns_null() =>
        Assert.Null(VisionResponseParser.ExtractJsonObject("{\"caption\":\"oops"));
}
