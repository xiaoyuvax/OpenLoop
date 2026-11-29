using System.Text.Json;
using OpenLoop.Service.Models;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>/models 清单的输出模态解析：decision / chat / 未声明（null）。</summary>
    public class ModelKindsTests
    {
        private static string Read(string json)
            => ModelKinds.Read(JsonDocument.Parse(json).RootElement);

        [Fact]
        public void Decision_output_modalities_is_a_decision_model()
        {
            Assert.Equal("decision", Read("""
                { "id": "Clef", "architecture": { "output_modalities": ["decision"] } }
                """));
        }

        [Fact]
        public void Top_level_output_is_honoured()
        {
            Assert.Equal("decision", Read("""
                { "id": "d3", "output": ["decision"] }
                """));
        }

        [Fact]
        public void Text_output_is_a_chat_model()
        {
            Assert.Equal("chat", Read("""
                { "id": "glm-5.3-flash", "architecture": { "output_modalities": ["text"] } }
                """));
        }

        [Fact]
        public void Modality_string_only_reads_the_output_side()
        {
            Assert.Equal("chat", Read("""
                { "id": "x", "architecture": { "modality": "text+image->text" } }
                """));
        }

        [Fact]
        public void Plain_id_without_output_metadata_is_unknown()
        {
            Assert.Null(Read("""
                { "id": "jev-1.13.0", "object": "model", "owned_by": "typesafe" }
                """));
        }

        [Theory]
        [InlineData("Clef")]
        [InlineData("d3")]
        [InlineData("d3-flash")]
        [InlineData("vendor/laya-2")]
        [InlineData("systemone.v1")]
        public void Known_decision_family_names_are_suspects(string id)
            => Assert.True(ModelKinds.IsDecisionName(id));

        [Theory]
        [InlineData("deepseek-v4-flash")]
        [InlineData("gemma-4-31b-it")]
        [InlineData("")]
        public void Other_names_are_not_suspects(string id)
            => Assert.False(ModelKinds.IsDecisionName(id));
    }
}
