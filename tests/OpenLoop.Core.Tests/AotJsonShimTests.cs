using System.Text.Json;
using OpenLoop.Core.Serialization;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class AotJsonShimTests
{
    private sealed class Nested
    {
        public int[] Values { get; set; }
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
