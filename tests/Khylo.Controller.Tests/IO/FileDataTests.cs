using System;
using Khylo.Controller.IO;
using Khylo.Controller.Library;
using Khylo.Controller.Providers;
using Khylo.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Khylo.Controller.Tests.IO;

public class FileDataTests
{
    private const string LibraryFolder = @"C:\Khylo\root\default\Films";
    private const string Shortcut = LibraryFolder + @"\media.mblink";

    // A library added as an 8.3 short path (the form %TEMP% takes on Windows) must get the location its folder will have,
    // which Windows writes out in full. Before the fix the short form was kept and the library scanned nothing.
    [Theory]
    [InlineData(@"C:\Users\FIRSTL~1.LAS\Videos", @"C:\Users\first.last\Videos")]
    [InlineData(@"C:\Users\first.last\Videos", @"C:\Users\first.last\Videos")]
    [InlineData("/home/first.last/Videos", "/home/first.last/Videos")]
    public void GetFilteredFileSystemEntries_Shortcut_UsesTheFolderFullName(string inShortcut, string fullName)
    {
        var folder = new FileSystemMetadata { FullName = fullName, Name = "Videos", IsDirectory = true, Exists = true };
        var args = new ItemResolveArgs(Mock.Of<IServerApplicationPaths>(), Mock.Of<ILibraryManager>()) { FileInfo = LibraryFolderInfo() };

        var entries = FileData.GetFilteredFileSystemEntries(
            DirectoryWith(new FileSystemMetadata { FullName = Shortcut, Name = "media.mblink", Exists = true }),
            LibraryFolder,
            FileSystemResolving(inShortcut, folder),
            PassThroughHost(),
            NullLogger.Instance,
            args);

        Assert.Equal(new[] { LibraryFolder, fullName }, args.PhysicalLocations);
        Assert.Same(folder, Assert.Single(entries));
    }

    // A file system that can't describe the folder (no full name) keeps the path as the shortcut gives it.
    [Fact]
    public void GetFilteredFileSystemEntries_NoFullName_KeepsTheShortcutPath()
    {
        const string Target = @"\\server\Media\Films";
        var args = new ItemResolveArgs(Mock.Of<IServerApplicationPaths>(), Mock.Of<ILibraryManager>()) { FileInfo = LibraryFolderInfo() };

        FileData.GetFilteredFileSystemEntries(
            DirectoryWith(new FileSystemMetadata { FullName = Shortcut, Name = "media.mblink", Exists = true }),
            LibraryFolder,
            FileSystemResolving(Target, new FileSystemMetadata()),
            PassThroughHost(),
            NullLogger.Instance,
            args);

        Assert.Equal(new[] { LibraryFolder, Target }, args.PhysicalLocations);
    }

    private static FileSystemMetadata LibraryFolderInfo()
        => new() { FullName = LibraryFolder, Name = "Films", IsDirectory = true, Exists = true };

    private static IDirectoryService DirectoryWith(params FileSystemMetadata[] entries)
    {
        var directory = new Mock<IDirectoryService>();
        directory.Setup(d => d.GetFileSystemEntries(LibraryFolder)).Returns(entries);
        return directory.Object;
    }

    private static IFileSystem FileSystemResolving(string target, FileSystemMetadata folder)
    {
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.IsShortcut(Shortcut)).Returns(true);
        fileSystem.Setup(f => f.ResolveShortcut(Shortcut)).Returns(target);
        fileSystem.Setup(f => f.GetDirectoryInfo(target)).Returns(folder);
        return fileSystem.Object;
    }

    private static IServerApplicationHost PassThroughHost()
    {
        var host = new Mock<IServerApplicationHost>();
        host.Setup(h => h.ExpandVirtualPath(It.IsAny<string>())).Returns<string>(p => p);
        return host.Object;
    }
}
