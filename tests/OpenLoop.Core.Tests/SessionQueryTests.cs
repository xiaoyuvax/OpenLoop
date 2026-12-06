using OpenLoop.Core.Tools;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class SessionQueryTests
    {
        private static List<SessionTurnText> Turns(int count, int toolLines = 0)
            => Enumerable.Range(1, count).Select(i => new SessionTurnText
            {
                User = $"问题{i}",
                Assistant = $"回答{i}",
                Tools = string.Join("\n", Enumerable.Range(1, toolLines).Select(k => $"step{k}"))
            }).ToList();

        [Fact]
        public void Offset_zero_returns_the_latest_count_turns()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(10), 0, 0, 3, 0, null);
            Assert.Contains("第 8-10 轮", text);
            Assert.Contains("问题10", text);
            Assert.DoesNotContain("问题7", text);
        }

        [Fact]
        public void Offset_and_count_pick_an_explicit_window()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(10), 2, 0, 2, 0, null);
            Assert.Contains("第 2-3 轮", text);
            Assert.Contains("问题2", text);
            Assert.Contains("还有 7 轮", text);
        }

        [Fact]
        public void Steps_limit_trims_tool_lines_and_says_how_many_were_dropped()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(1, toolLines: 3), 0, 0, 1, 1, null);
            Assert.Contains("step1", text);
            Assert.DoesNotContain("step2", text);
            Assert.Contains("已省略后 2", text);
        }

        [Fact]
        public void Step_window_starts_at_the_given_step_and_numbers_each_line()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(2, toolLines: 5), 0, 3, 1, 2, null);
            Assert.Contains("[3] step3", text);
            Assert.Contains("[4] step4", text);
            Assert.DoesNotContain("[2] step2", text);
            Assert.Contains("已省略前 2", text);
            Assert.Contains("继续读请设 step=5", text);
        }

        [Fact]
        public void Step_window_applies_to_every_turn_in_the_range()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(2, toolLines: 5), 1, 2, 2, 2, null);
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "\\[2\\] step2").Count);
            Assert.DoesNotContain("[1] step1", text);
        }

        [Fact]
        public void Query_reports_total_hits_and_pages_by_hit_index()
        {
            var turns = Turns(10)
                .Select((t, i) => new SessionTurnText
                {
                    User = i == 6 ? "needle 在用户消息里" : t.User,
                    Tools = t.Tools,
                    Assistant = i == 2 ? "这里提到 needle" : t.Assistant
                })
                .ToList();
            string all = SessionQuery.Render("T", "运行中", turns, 0, 0, 50, 0, "needle");
            Assert.Contains("命中 2 轮", all);

            string second = SessionQuery.Render("T", "运行中", turns, 2, 0, 1, 0, "needle");
            Assert.Contains("第 2-2 条", second);
            Assert.Contains("needle 在用户消息里", second);
            Assert.DoesNotContain("这里提到 needle", second);
        }

        [Fact]
        public void Query_without_hits_says_zero()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(3), 0, 0, 6, 0, "missing");
            Assert.Contains("0 轮命中", text);
        }

        [Fact]
        public void Regex_query_matches_by_pattern()
        {
            var turns = Turns(5)
                .Select((t, i) => new SessionTurnText
                {
                    User = i == 1 ? "调用 Foo(1) 成功" : t.User,
                    Tools = i == 3 ? "step Foo(2)" : t.Tools,
                    Assistant = t.Assistant
                })
                .ToList();
            string text = SessionQuery.Render("T", "运行中", turns, 0, 0, 50, 0, @"re:Foo\(\d+\)");
            Assert.Contains("命中 2 轮", text);
            Assert.Contains("Foo(1)", text);
            Assert.Contains("Foo(2)", text);
        }

        [Fact]
        public void Regex_query_reports_invalid_pattern()
        {
            string text = SessionQuery.Render("T", "运行中", Turns(3), 0, 0, 6, 0, "re:(");
            Assert.Contains("无效", text);
        }

        [Fact]
        public void Regex_prefix_is_case_sensitive_but_body_is_not()
        {
            var turns = Turns(2)
                .Select((t, i) => new SessionTurnText
                {
                    User = i == 0 ? "ERROR happened" : t.User,
                    Tools = t.Tools,
                    Assistant = t.Assistant
                })
                .ToList();
            string text = SessionQuery.Render("T", "运行中", turns, 0, 0, 50, 0, "re:error");
            Assert.Contains("命中 1 轮", text);
        }
    }
}
