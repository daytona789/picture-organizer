using PictureOrganizer.Core.Catalog;
using Xunit;

namespace PictureOrganizer.Core.Tests;

public sealed class CatalogPathsTests
{
    [Theory]
    [InlineData(@"C:\Photos\Trip", @"C:\Photos\Trip")]
    [InlineData("C:/Photos/Trip/", @"C:\Photos\Trip")]
    [InlineData(@"C:\Photos//Trip\", @"C:\Photos\Trip")]
    [InlineData(@"  C:\Photos  ", @"C:\Photos")]
    public void Normalize_canonicalizes_separators_duplicates_and_edges(string input, string expected)
    {
        Assert.Equal(expected, CatalogPaths.Normalize(input));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share")]
    public void Normalize_keeps_roots_intact(string root)
    {
        Assert.Equal(root, CatalogPaths.Normalize(root));
    }

    [Fact]
    public void Normalize_preserves_unc_leading_double_separator()
    {
        Assert.Equal(@"\\server\share\pics", CatalogPaths.Normalize("//server/share/pics"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_rejects_empty_input(string input)
    {
        Assert.Throws<ArgumentException>(() => CatalogPaths.Normalize(input));
    }
}
