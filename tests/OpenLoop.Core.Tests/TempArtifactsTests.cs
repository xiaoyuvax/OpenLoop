using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class TempArtifactsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-temp-artifacts", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private string Temp(string name) => Path.Combine(TempArtifacts.RootPath(_root), name);

    private void Seed(string category, string file, int bytes)
    {
        string path = Path.Combine(Temp(category), file);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, new byte[bytes]);
    }

    [Fact]
    public void Plan_lists_categories_with_bytes_and_creates_nothing()
    {
        Seed("images", "a.bin", 10);
        Seed("images", "sub/b.bin", 20);
        Seed("cache", "c.bin", 5);

        var plan = TempArtifacts.Plan(_root);

        Assert.Equal(2, plan.Categories.Count);
        var images = plan.Categories.Single(c => c.Name == "images");
        Assert.Equal(30, images.Bytes);
        Assert.Equal(2, images.Files);
        Assert.Equal(35, plan.TotalBytes);
        Assert.Equal(3, plan.TotalFiles);
        // 盘点只读：内容原样
        Assert.True(File.Exists(Path.Combine(Temp("images"), "sub", "b.bin")));
    }

    [Fact]
    public void Plan_on_missing_root_is_empty_and_does_not_create_it()
    {
        var plan = TempArtifacts.Plan(_root);

        Assert.Empty(plan.Categories);
        Assert.Equal(0, plan.TotalBytes);
        Assert.False(Directory.Exists(TempArtifacts.RootPath(_root)));
    }

    [Fact]
    public void Apply_deletes_only_selected_categories()
    {
        Seed("images", "a.bin", 10);
        Seed("cache", "c.bin", 5);

        var result = TempArtifacts.Apply(_root, new[] { "images", "没这一类" });

        Assert.Equal(1, result.RemovedCategories);
        Assert.Equal(10, result.FreedBytes);
        Assert.Empty(result.Failed);
        Assert.False(Directory.Exists(Temp("images")));
        Assert.True(Directory.Exists(Temp("cache")));
    }

    [Fact]
    public void Apply_ignores_paths_outside_the_tmp_root()
    {
        Directory.CreateDirectory(_root);
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "keep.bin"), new byte[4]);

        var result = TempArtifacts.Apply(_root, new[] { "..\\outside", "..", "" });

        Assert.Equal(0, result.RemovedCategories);
        Assert.True(File.Exists(Path.Combine(outside, "keep.bin")));
    }
}
