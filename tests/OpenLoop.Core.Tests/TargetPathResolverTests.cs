using System;
using System.IO;
using OpenLoop.Core.Agent;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class TargetPathResolverTests : IDisposable
    {
        private readonly string _root;

        public TargetPathResolverTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "tcf-path-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(Path.Combine(_root, "docs", "deep"));
            File.WriteAllText(Path.Combine(_root, "docs", "plan.md"), "x");
            File.WriteAllText(Path.Combine(_root, "docs", "deep", "notes.txt"), "x");
            File.WriteAllText(Path.Combine(_root, "README.md"), "x");
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [Theory]
        [InlineData("docs/plan.md")]
        [InlineData("/docs/plan.md")]
        [InlineData("./docs/plan.md")]
        [InlineData("docs\\plan.md")]
        [InlineData("plan.md")]
        public void Resolves_relative_spellings_to_the_same_file(string input)
        {
            var hit = TargetPathResolver.Resolve(_root, input, out _);
            Assert.NotNull(hit);
            Assert.False(hit.IsFolder);
            Assert.Equal(Path.Combine(_root, "docs", "plan.md"), hit.FullPath, ignoreCase: true);
        }

        [Fact]
        public void Resolves_folder_by_short_name()
        {
            var hit = TargetPathResolver.Resolve(_root, "docs", out _);
            Assert.NotNull(hit);
            Assert.True(hit.IsFolder);
            Assert.Equal(Path.Combine(_root, "docs"), hit.FullPath, ignoreCase: true);
        }

        [Fact]
        public void Empty_input_is_the_workspace_root()
        {
            var hit = TargetPathResolver.Resolve(_root, "  ", out _);
            Assert.NotNull(hit);
            Assert.True(hit.IsFolder);
            Assert.Equal(Path.GetFullPath(_root), hit.FullPath, ignoreCase: true);
        }

        [Fact]
        public void Typo_is_only_a_suggestion_not_an_open()
        {
            // 拼写相近不等于「文件存在」：不静默打开另一项，只把最像的列出来
            var hit = TargetPathResolver.Resolve(_root, "pln.md", out var suggestions);
            Assert.Null(hit);
            Assert.Contains(suggestions, s => s.EndsWith("plan.md", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Missing_path_reports_at_most_three_suggestions()
        {
            var hit = TargetPathResolver.Resolve(_root, "nothing-here.md", out var suggestions);
            Assert.Null(hit);
            Assert.InRange(suggestions.Count, 1, TargetPathResolver.MaxSuggestions);
        }

        [Fact]
        public void Absolute_outside_path_is_flagged()
        {
            string outside = Path.Combine(Path.GetTempPath(), "tcf-outside-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
            File.WriteAllText(outside, "x");
            try
            {
                var hit = TargetPathResolver.Resolve(_root, outside, out _);
                Assert.NotNull(hit);
                Assert.True(hit.OutsideWorkspace);
            }
            finally
            {
                File.Delete(outside);
            }
        }

        [Fact]
        public void Parent_spelling_is_outside_and_fuzzy_scan_stays_inside()
        {
            var parent = TargetPathResolver.Resolve(_root, "..", out _);
            Assert.NotNull(parent);
            Assert.True(parent.OutsideWorkspace);
            Assert.False(TargetPathResolver.Inside(_root, parent.FullPath));
            // 模糊扫描只认工作区内的名字：给一个只存在于父目录的名字，不能命中
            string sibling = Path.GetFileName(_root) + "-sibling";
            Assert.Null(TargetPathResolver.Resolve(_root, sibling, out _));
        }

        [Fact]
        public void Missing_absolute_path_does_not_open_a_same_named_workspace_file()
        {
            // 绝对路径不存在时不能回落到工作区里同名的另一项（docs/plan.md 就在工作区里）
            string missing = Path.Combine(Path.GetTempPath(), "tcf-nope-" + Guid.NewGuid().ToString("N")[..8], "plan.md");
            var hit = TargetPathResolver.Resolve(_root, missing, out var suggestions);
            Assert.Null(hit);
            Assert.InRange(suggestions.Count, 1, TargetPathResolver.MaxSuggestions);
        }

        [Fact]
        public void Missing_parent_relative_path_does_not_open_a_same_named_workspace_file()
        {
            var hit = TargetPathResolver.Resolve(_root, @"..\nope\plan.md", out _);
            Assert.Null(hit);
        }

        [Fact]
        public void Candidates_list_one_level_matching_the_prefix()
        {
            var root = TargetPathResolver.Candidates(_root, "");
            Assert.Contains(root, c => c.IsFolder && c.Relative == "docs");

            var docs = TargetPathResolver.Candidates(_root, "docs\\");
            Assert.Contains(docs, c => !c.IsFolder && c.Relative.EndsWith("plan.md", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(docs, c => c.IsFolder && c.Relative.EndsWith("deep", StringComparison.OrdinalIgnoreCase));

            var filtered = TargetPathResolver.Candidates(_root, "docs\\pl");
            Assert.Single(filtered);
            Assert.False(filtered[0].IsFolder);
        }

        [Fact]
        public void Candidates_match_names_in_subfolders_when_no_directory_is_typed()
        {
            // 只写文件名（/tcf DESIGN）也要命中 docs 里的文件，不能只列当前一层
            var hit = TargetPathResolver.Candidates(_root, "plan");
            Assert.Contains(hit, c => !c.IsFolder && c.Relative.EndsWith("plan.md", StringComparison.OrdinalIgnoreCase)
                && c.Relative.Contains('\\'));
            // 写全了目录就不往下找别的目录
            var docsOnly = TargetPathResolver.Candidates(_root, "docs\\plan");
            Assert.Single(docsOnly);
            Assert.False(docsOnly[0].IsFolder);
        }

        [Fact]
        public void Candidates_never_leave_the_workspace()
        {
            Assert.Empty(TargetPathResolver.Candidates(_root, "..\\"));
            Assert.Empty(TargetPathResolver.Candidates(_root, ".."));
            Assert.Empty(TargetPathResolver.Candidates(_root, "C:\\"));
            Assert.Empty(TargetPathResolver.Candidates(_root, "missing\\"));
        }

        [Fact]
        public void Recommended_lists_openable_files_root_first()
        {
            var items = TargetPathResolver.Recommended(_root, 12);
            Assert.NotEmpty(items);
            Assert.All(items, item => Assert.False(item.IsFolder));
            Assert.Contains(items, i => i.Relative.EndsWith("README.md", StringComparison.OrdinalIgnoreCase));
            // 工作区根的文件排在工作区内的文件之前
            int rootIndex = items.ToList().FindIndex(i => i.Relative.EndsWith("README.md", StringComparison.OrdinalIgnoreCase));
            int nestedIndex = items.ToList().FindIndex(i => i.Relative.Contains('\\'));
            if (nestedIndex >= 0) Assert.True(rootIndex < nestedIndex);
        }
    }
}
