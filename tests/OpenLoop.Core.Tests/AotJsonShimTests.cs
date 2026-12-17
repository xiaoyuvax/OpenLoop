using System.Text.Json;
using OpenLoop.Core.Serialization;
using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class AotJsonShimTests
{
    private sealed class Nested
    {
        public int[] Values { get; set; }
    }

    private sealed class Versioned
    {
        public VersionNumber Version { get; set; }
    }

    [Fact]
    public void Reader_honours_custom_converter()
    {
        var current = AotJsonReader.Read<Versioned>("{\"Version\":\"1.4\"}", new JsonSerializerOptions());
        Assert.Equal(new VersionNumber(1, 4), current.Version);

        var legacy = AotJsonReader.Read<Versioned>("{\"Version\":3}", new JsonSerializerOptions());
        Assert.Equal(new VersionNumber(3, 0), legacy.Version);

        var objectForm = System.Text.Json.JsonSerializer.Deserialize<Versioned>(
            "{\"Version\":{\"major\":2,\"minor\":5,\"display\":\"v2.5\"}}", new JsonSerializerOptions());
        Assert.Equal(new VersionNumber(2, 5), objectForm.Version);
    }

    [Fact]
    public void Writer_honours_custom_converter()
    {
        string json = AotJsonWriter.Write(new Versioned { Version = new VersionNumber(1, 4) },
            new JsonSerializerOptions());

        Assert.Equal("{\"Version\":\"1.4\"}", json);
    }

    [Fact]
    public void Reader_failure_names_the_dto_and_member()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => AotJsonReader.Read<Nested>("{\"Values\":[\"x\"]}", new JsonSerializerOptions()));

        Assert.StartsWith(AotJsonReader.FailurePrefix, ex.Message);
        Assert.Contains("Nested", ex.Message);
        Assert.Contains("Values", ex.Message);
    }

    [Fact]
    public void Reader_still_reads_nested_arrays()
    {
        Nested value = AotJsonReader.Read<Nested>("{\"Values\":[1,2]}", new JsonSerializerOptions());

        Assert.Equal(new[] { 1, 2 }, value.Values);
    }
}
