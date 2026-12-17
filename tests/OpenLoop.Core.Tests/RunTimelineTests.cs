using OpenLoop.Core.Agent;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class RunTimelineTests
    {
        [Fact]
        public void InterleavesThinkingAndToolBlocksInOrder()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("先看看仓库。");
            timeline.Tool("Grep(a) · 1s");
            timeline.Thinking("再看文件。");
            timeline.Tool("Read(b) · 2s");

            Assert.Equal(
                "先看看仓库。\n\nGrep(a) · 1s\n\n再看文件。\n\nRead(b) · 2s",
                timeline.Render());
        }

        [Fact]
        public void ConsecutiveThinkingPiecesJoinOneBlock()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("片段");
            timeline.Thinking("拼接");

            Assert.Equal("片段拼接", timeline.Render());
        }

        [Fact]
        public void DropThinkingRemovesOnlyThePartialTail()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("第一轮");
            timeline.Tool("Grep(a) · 1s");
            timeline.Thinking("重发中的半截");
            timeline.DropThinking();

            Assert.Equal("第一轮\n\nGrep(a) · 1s", timeline.Render());
        }

        [Fact]
        public void EmptyTimelineRendersNothing()
        {
            Assert.Equal("", new RunTimeline().Render());
        }

        [Fact]
        public void RenderPhasesSplitsAfterAnswer()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("想");
            timeline.Answer("正文一。");
            timeline.Thinking("再想");
            timeline.Answer("正文二。");

            // 整轮时间线仍只含思维与工具（正文由分段渲染，避免折叠区重复正文）
            Assert.Equal("想\n\n再想", timeline.Render());

            var phases = timeline.RenderPhases();
            Assert.Equal(2, phases.Count);
            Assert.Equal((0, 0, "想", "正文一。"), phases[0]);
            Assert.Equal((0, 0, "再想", "正文二。"), phases[1]);
        }

        [Fact]
        public void RoundPhasesCarryStepAnchorButNoStepSpan()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("想一");
            timeline.Answer("正文一。");
            timeline.Thinking("想二");
            timeline.Answer("正文二。");
            timeline.Step();
            timeline.Thinking("想三");
            timeline.Answer("正文三。");

            var phases = timeline.RenderPhases(PhaseStyle.Round);
            Assert.Equal(3, phases.Count);
            // 按轮照样在「正文后又出现思维」处切段；每段带本段起始步号作锚点，
            // 但 StepSpan=0 表示按轮：界面不显示「第 N 步」。
            Assert.Equal((1, 0, "想一", "正文一。"), phases[0]);
            Assert.Equal((1, 0, "想二", "正文二。"), phases[1]);
            Assert.Equal((2, 0, "想三", "正文三。"), phases[2]);
        }

        [Fact]
        public void RenderPhasesKeepsMidSentenceAnswerInOnePhase()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("想");
            timeline.Answer("这些改动要在下一次迭代换版（A/I/");
            timeline.Tool("Read(AGENTS.md) · 1s");
            timeline.Answer("壳）后才对运行中的 Loop 生效。");

            var phases = timeline.RenderPhases();
            Assert.Single(phases);
            Assert.Equal("这些改动要在下一次迭代换版（A/I/壳）后才对运行中的 Loop 生效。", phases[0].Answer);
            Assert.Contains("Read(AGENTS.md)", phases[0].Thinking);
        }

        [Fact]
        public void RenderPhasesWithoutAnswerIsOneOpenPhase()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("想");
            timeline.Answer("正文一。");
            timeline.Thinking("还在流");

            var phases = timeline.RenderPhases();
            Assert.Equal(2, phases.Count);
            Assert.Equal((0, 0, "想", "正文一。"), phases[0]);
            Assert.Equal((0, 0, "还在流", ""), phases[1]);

            Assert.Equal((0, 0, "", ""), new RunTimeline().RenderPhases()[0]);
        }

        [Fact]
        public void FeedAnswerTailAppendsThrottledTailOnly()
        {
            var timeline = new RunTimeline();
            timeline.Thinking("思考");
            timeline.Answer("前半");
            timeline.FeedAnswerTail("前半后半");

            var phases = timeline.RenderPhases();
            Assert.Single(phases);
            Assert.Equal((0, 0, "思考", "前半后半"), phases[0]);

            timeline.FeedAnswerTail("完全对不上的文本");
            Assert.Equal("前半后半", timeline.RenderPhases()[0].Answer);
        }

        [Fact]
        public void AnswerAndToolBumpVersionForPhasesDirty()
        {
            var timeline = new RunTimeline();
            int v0 = timeline.Version;
            timeline.Thinking("想");
            int v1 = timeline.Version;
            Assert.True(v1 > v0, "Thinking must bump Version");

            timeline.Answer("正文");
            Assert.True(timeline.Version > v1,
                "Answer must bump Version, otherwise SyncPhases dirty flag stays equal and phases never refresh");

            int v2 = timeline.Version;
            timeline.Tool("Read(a) · 1s");
            Assert.True(timeline.Version > v2, "Tool must bump Version");
        }

        [Fact]
        public void FeedAnswerTailBumpsVersionSoSyncPhasesPicksUpTail()
        {
            var timeline = new RunTimeline();
            timeline.Answer("前半");
            int before = timeline.Version;
            timeline.FeedAnswerTail("前半后半");

            Assert.True(timeline.Version > before, "FeedAnswerTail must bump Version");
            Assert.Equal("前半后半", timeline.RenderPhases()[0].Answer);
        }

        [Fact]
        public void StepStyleSplitsEveryModelRequest()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("想一");
            timeline.Answer("正文一。");
            timeline.Step();
            timeline.Thinking("想二");
            timeline.Answer("正文二。");

            var phases = timeline.RenderPhases(PhaseStyle.Step);
            Assert.Equal(2, phases.Count);
            Assert.Equal((1, 1, "想一", "正文一。"), phases[0]);
            Assert.Equal((2, 1, "想二", "正文二。"), phases[1]);
        }

        [Fact]
        public void StepStyleMergesStepsThatBreakMidSentence()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("想一");
            timeline.Answer("这些改动要在下一次迭代换版（A/I/");
            timeline.Step();
            timeline.Thinking("想二");
            timeline.Answer("壳）后才生效。");

            // 上一步正文停在半句：并到下一段，别把一句话劈到两个折叠区之间
            var phases = timeline.RenderPhases(PhaseStyle.Step);
            Assert.Single(phases);
            Assert.Equal(1, phases[0].Step);
            Assert.Equal(2, phases[0].StepSpan);
            Assert.Equal("想一\n\n想二", phases[0].Thinking);
            Assert.Equal("这些改动要在下一次迭代换版（A/I/壳）后才生效。", phases[0].Answer);
        }

        [Fact]
        public void StepStyleKeepsToolLinesInThinking()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("先看仓库。");
            timeline.Tool(">> Read[src] · 1s");
            timeline.Step();
            timeline.Answer("改完了。");

            var phases = timeline.RenderPhases(PhaseStyle.Step);
            Assert.Equal(2, phases.Count);
            Assert.Contains(">> Read[src] · 1s", phases[0].Thinking);
            Assert.Equal("", phases[0].Answer);
            Assert.Equal((2, 1, "", "改完了。"), phases[1]);
        }

        [Fact]
        public void StepToolsPutsToolLinesInBodyInOrder()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("先看仓库。");
            timeline.Answer("改这里。");
            timeline.Tool(">> Read[src] · 1s");
            timeline.Answer("改完了。");

            var phases = timeline.RenderPhases(PhaseStyle.StepTools);
            Assert.Single(phases);
            // 工具行在正文里、与正文同序；折叠区只剩思维
            Assert.Equal("先看仓库。", phases[0].Thinking);
            Assert.Equal("改这里。\n>> Read[src] · 1s\n改完了。", phases[0].Answer);
            // 整轮时间线仍是思维 + 工具（正文不进折叠区）
            Assert.Equal("先看仓库。\n\n>> Read[src] · 1s", timeline.Render());
        }

        [Fact]
        public void ForcedSplitAtNoteStepBreaksTheThinkingChain()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("想一");
            timeline.Answer("正文一停在半句");
            timeline.Step();
            timeline.Thinking("想二");
            timeline.Answer("接着写。");

            // 没有宿主消息锚点：正文停在半句 → 合成一段
            Assert.Single(timeline.RenderPhases(PhaseStyle.Round));
            // 宿主消息（上下文压缩）锚在第 1 步之后：下一步（第 2 步）开始处强制切段，提示才能插进思维链中间
            var phases = timeline.RenderPhases(PhaseStyle.Round, [2]);
            Assert.Equal(2, phases.Count);
            Assert.Equal((1, 0, "想一", "正文一停在半句"), phases[0]);
            Assert.Equal((2, 0, "想二", "接着写。"), phases[1]);
        }

        [Fact]
        public void ForcedSplitAtNoteStepWinsOverStepStyleMerge()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("想一");
            timeline.Answer("半句");
            timeline.Step();
            timeline.Thinking("想二");
            timeline.Answer("后半句。");

            Assert.Single(timeline.RenderPhases(PhaseStyle.Step));
            var phases = timeline.RenderPhases(PhaseStyle.Step, [2]);
            Assert.Equal(2, phases.Count);
            Assert.Equal((1, 1, "想一", "半句"), phases[0]);
            Assert.Equal((2, 1, "想二", "后半句。"), phases[1]);
        }

        [Fact]
        public void ForcedSplitAtLastStepLeavesNoEmptyPhase()
        {
            var timeline = new RunTimeline();
            timeline.Step();
            timeline.Thinking("想一");
            timeline.Answer("正文一。");
            timeline.Step();

            Assert.Single(timeline.RenderPhases(PhaseStyle.Round, [2]));
            var phases = timeline.RenderPhases(PhaseStyle.Step, [2]);
            Assert.Single(phases);
            Assert.Equal("正文一。", phases[0].Answer);
        }

        [Fact]
        public void StyleOfFallsBackToRound()
        {
            Assert.Equal(PhaseStyle.Round, RunTimeline.StyleOf(null));
            Assert.Equal(PhaseStyle.Round, RunTimeline.StyleOf(""));
            Assert.Equal(PhaseStyle.Round, RunTimeline.StyleOf("轮"));
            Assert.Equal(PhaseStyle.Step, RunTimeline.StyleOf("step"));
            Assert.Equal(PhaseStyle.StepTools, RunTimeline.StyleOf(" step-tools "));
        }
    }
}
