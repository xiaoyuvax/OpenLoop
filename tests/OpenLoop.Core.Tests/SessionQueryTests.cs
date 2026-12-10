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

        [Fact]
        public void Last_turn_assistant_is_never_truncated()
        {
            string longText = string.Join("", Enumerable.Repeat("判断", 300));   // 600 字 > 500 截断线
            var turns = new List<SessionTurnText>
            {
                new() { User = "u1", Assistant = "短回复" },
                new() { User = "u2", Assistant = longText }
            };
            string text = SessionQuery.Render("T", "已结束", turns, 0, 0, 50, 0, null);
            Assert.Contains(longText, text);            // 最后一轮回复给全文
            Assert.DoesNotContain("回复未完", text);    // 且不带可续读提示
        }

        [Fact]
        public void Earlier_long_assistant_is_truncated_with_resume_hint()
        {
            string longText = string.Join("", Enumerable.Repeat("判断", 300));
            var turns = new List<SessionTurnText>
            {
                new() { User = "u1", Assistant = longText },
                new() { User = "u2", Assistant = "短回复" }
            };
            string text = SessionQuery.Render("T", "已结束", turns, 0, 0, 50, 0, null);
            Assert.DoesNotContain(longText, text);
            Assert.Contains("回复未完", text);          // 早期长回复截断并给续读提示
            Assert.Contains("offset=该轮号", text);
        }

        [Fact]
        public void Search_offset_out_of_range_explains_hit_index_semantics()
        {
            var turns = Turns(3)
                .Select((t, i) => new SessionTurnText
                {
                    User = i == 1 ? "needle 在中间" : t.User,
                    Tools = t.Tools,
                    Assistant = t.Assistant
                })
                .ToList();
            string text = SessionQuery.Render("T", "已结束", turns, 9, 0, 50, 0, "needle");
            Assert.Contains("offset=9 超出范围", text);
            Assert.Contains("命中序号", text);          // 明说检索模式下 offset 是命中序号不是轮号
        }

        [Fact]
        public void Hits_carry_turn_step_and_the_matched_word()
        {
            var turn = new SessionTurnText
            {
                User = "开头 needle 结尾",
                Tools = "line1\nline2 needle",
                Assistant = "回答里也有 needle"
            };
            var matcher = SessionQuery.Matcher("needle");
            var hits = SessionQuery.Hits(matcher, turn, 4, 8);

            Assert.Equal(3, hits.Count);
            // 用户消息不成步：轮号有、步号为 0
            Assert.Equal(new[] { 4, 4, 4 }, hits.Select(h => h.Turn));
            Assert.Equal(new[] { 0, 2, 0 }, hits.Select(h => h.Step));
            Assert.Equal(new[] { SessionHitField.User, SessionHitField.Tool, SessionHitField.Assistant },
                hits.Select(h => h.Field));
            Assert.All(hits, h => Assert.Equal("needle", h.Match));
            Assert.Equal("开头", hits[0].Before);
            Assert.Equal("line2", hits[1].Before);
        }

        [Fact]
        public void Hits_context_is_clipped_with_ellipsis()
        {
            string longText = new string('a', 100) + "needle" + new string('b', 100);
            var hits = SessionQuery.Hits(SessionQuery.Matcher("needle"),
                new SessionTurnText { User = longText }, 1, 8);

            var hit = Assert.Single(hits);
            Assert.StartsWith("…", hit.Before);
            Assert.EndsWith("…", hit.After);
            Assert.Equal(8, hit.Before.Length - 1);
            Assert.Equal(8, hit.After.Length - 1);
        }

        [Fact]
        public void Hits_context_folds_newlines_into_spaces()
        {
            var hits = SessionQuery.Hits(SessionQuery.Matcher("needle"),
                new SessionTurnText { Assistant = "第一行\nneedle\r\n第三行" }, 1, 20);

            var hit = Assert.Single(hits);
            Assert.DoesNotContain("\n", hit.Before + hit.After);
            Assert.Equal("第三行", hit.After.Trim());
            Assert.Equal("第一行", hit.Before.Trim());
            // 换行折成空格后不留下连续空白
            Assert.DoesNotContain("  ", hit.Before + hit.After);
        }

        [Fact]
        public void Matcher_is_case_insensitive_for_literal_and_regex()
        {
            var literal = SessionQuery.Matcher("NeEdLe");
            Assert.True(literal.Any("xx NEedle yy"));
            Assert.Equal(2, literal.Count("needle needle"));

            var regex = SessionQuery.Matcher("re:ne+dle");
            Assert.True(regex.IsRegex);
            Assert.True(regex.Any("NEEEDLE"));

            Assert.Null(SessionQuery.Matcher("   "));
            Assert.NotNull(SessionQuery.Matcher("re:(")?.Error);
            Assert.Empty(SessionQuery.Hits(SessionQuery.Matcher("re:("),
                new SessionTurnText { User = "anything" }, 1));
        }
    }
}
