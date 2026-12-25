using System.Diagnostics;
using ProjectManagement.Features.MediaLibrary.Domain;
using ProjectManagement.Features.MediaLibrary.Services;

namespace ProjectManagement.Tests.MediaLibrary;

/// <summary>
/// Scans never index links, but a catalogued file or folder could later be replaced by a
/// symbolic link pointing outside the source folder. Serving must not follow it.
/// </summary>
public sealed class MediaFileLinkServingTests : IDisposable
{
    private readonly string _workspace = Path.Combine(Path.GetTempPath(), $"media-links-{Guid.NewGuid():N}");
    private readonly string _root;
    private readonly string _outside;

    public MediaFileLinkServingTests()
    {
        _root = Path.Combine(_workspace, "share");
        _outside = Path.Combine(_workspace, "outside");
        Directory.CreateDirectory(Path.Combine(_root, "album"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "secret.json"), "{\"password\":\"x\"}");
        File.WriteAllText(Path.Combine(_root, "album", "photo.jpg"), "jpeg");
    }

    public void Dispose()
    {
        if (Directory.Exists(_workspace))
        {
            Directory.Delete(_workspace, recursive: true);
        }
    }

    [Fact]
    public async Task A_regular_file_is_served()
    {
        var descriptor = await ResolveAsync("album/photo.jpg");

        Assert.NotNull(descriptor);
    }

    [SymbolicLinkFact]
    public async Task A_file_replaced_by_a_symbolic_link_is_not_served()
    {
        var linked = Path.Combine(_root, "album", "swapped.jpg");
        File.CreateSymbolicLink(linked, Path.Combine(_outside, "secret.json"));

        Assert.Null(await ResolveAsync("album/swapped.jpg"));
    }

    [SymbolicLinkFact]
    public async Task A_folder_replaced_by_a_symbolic_link_is_not_served()
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "linked-folder"), _outside);

        Assert.Null(await ResolveAsync("linked-folder/secret.json"));
    }

    // Windows lets any user make a junction, so this runs where symbolic links are not allowed.
    [Fact]
    public async Task A_folder_replaced_by_a_junction_is_not_served()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // junctions exist only on Windows
        }

        var junction = Path.Combine(_root, "junction-folder");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{_outside}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        })!)
        {
            await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }

        Assert.True(File.Exists(Path.Combine(junction, "secret.json"))); // the link works
        Assert.Null(await ResolveAsync("junction-folder/secret.json"));
        Directory.Delete(junction); // the link only, before the clean-up deletes folders
    }

    private Task<MediaContentDescriptor?> ResolveAsync(string relativePath)
        => new FileSystemMediaContentProvider(new FileSystemPathResolver()).ResolveAsync(
            new MediaAsset
            {
                Origin = MediaAssetOrigin.ExternalFile,
                RelativePath = relativePath,
                OriginalFileName = Path.GetFileName(relativePath),
                ContentType = "image/jpeg",
                Source = new MediaLibrarySource { RootPath = _root }
            },
            CancellationToken.None);
}

/// <summary>
/// Skipped only on a Windows PC that does not let this user make symbolic links (that needs
/// Developer Mode or an administrator). Everywhere else, CI included, the test runs.
/// </summary>
internal sealed class SymbolicLinkFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> Allowed = new(CanCreate);

    public SymbolicLinkFactAttribute()
    {
        if (!Allowed.Value)
        {
            Skip = "Windows does not let this user create symbolic links. Turn on Developer Mode to run this test.";
        }
    }

    private static bool CanCreate()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        var link = Path.Combine(Path.GetTempPath(), $"link-check-{Guid.NewGuid():N}");
        try
        {
            File.CreateSymbolicLink(link, link + "-target");
            File.Delete(link);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
