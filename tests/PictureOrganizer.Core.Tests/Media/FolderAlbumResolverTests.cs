using PictureOrganizer.Core.Media;
using Xunit;

namespace PictureOrganizer.Core.Tests.Media;

public sealed class FolderAlbumResolverTests
{
    [Theory]
    [InlineData(@"C:\Takeout\Google Photos\Summer in Italy 2023", @"C:\Takeout", "Summer in Italy 2023")]
    [InlineData(@"C:\Takeout\Google Photos\Ardennen Weekend\", @"C:\Takeout\Google Photos", "Ardennen Weekend")]
    [InlineData(@"D:\Photos\Family\Birthday Party", @"D:\Photos", "Birthday Party")]
    [InlineData(@"/mnt/photos/Camping Trip", @"/mnt/photos", "Camping Trip")]
    public void Resolves_valid_album_folder_names(string directoryPath, string libraryRootPath, string expected)
    {
        var actual = FolderAlbumResolver.ResolveAlbumTitle(directoryPath, libraryRootPath);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(@"C:\Photos", @"C:\Photos")]
    [InlineData(@"C:\Photos\", @"C:\Photos")]
    [InlineData(@"c:\photos", @"C:\Photos\")]
    public void Excludes_library_root_directory(string directoryPath, string libraryRootPath)
    {
        Assert.Null(FolderAlbumResolver.ResolveAlbumTitle(directoryPath, libraryRootPath));
    }

    [Theory]
    [InlineData(@"C:\Takeout\Google Photos\Photos from 2018")]
    [InlineData(@"C:\Takeout\Google Photos\Photos from 2024")]
    [InlineData(@"C:\Takeout\Google Photos\Photos de 2021")]
    [InlineData(@"C:\Takeout\Google Photos\Fotos von 2020")]
    [InlineData(@"C:\Takeout\Google Photos\Fotos de 2019")]
    [InlineData(@"C:\Takeout\Google Photos\Foto dal 2022")]
    [InlineData(@"C:\Takeout\Google Photos\Foto's uit 2023")]
    [InlineData(@"C:\Takeout\Google Photos\Trash")]
    [InlineData(@"C:\Takeout\Google Photos\Archive")]
    [InlineData(@"C:\Takeout\Google Photos\Bin")]
    [InlineData(@"C:\Takeout\Google Photos")]
    [InlineData(@"C:\Takeout")]
    [InlineData(@"C:\Phone\DCIM")]
    [InlineData(@"C:\Phone\DCIM\100APPLE")]
    [InlineData(@"C:\Phone\DCIM\101CANON")]
    [InlineData(@"C:\Phone\Camera")]
    [InlineData(@"C:\Phone\Screenshots")]
    [InlineData(@"C:\Photos\2022")]
    [InlineData(@"C:\Photos\2022-08")]
    [InlineData(@"C:\Photos\2022_08")]
    [InlineData(@"C:\Photos\2022-08-15")]
    [InlineData("")]
    [InlineData("   ")]
    public void Excludes_chronological_and_system_folders(string directoryPath)
    {
        Assert.Null(FolderAlbumResolver.ResolveAlbumTitle(directoryPath, @"C:\Root"));
    }
}
