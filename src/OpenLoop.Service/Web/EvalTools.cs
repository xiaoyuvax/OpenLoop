using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 问题账本起的评测会话用它跑一侧考核：真正执行在 I 里，这里只启动 + 轮询进度。
    /// 会话可见、留历史；账本窗口与 Harness 页读同一份候选包状态。
    /// </summary>
    public sealed class RunEvalTool : ITool
    {
        private readonly string _workspace;

        public RunEvalTool(string workspace) => _workspace = workspace;

        public string Name => "RunEval";
        public string Description =>
            "跑候选评测的一侧：role=baseline 用基线激活集，role=candidate 用候选包。" +
            "整套考核题在 I 里执行，这里等结果返回；只在「问题账本」启动的评测会话里用，不要自己读题或改账本。";
        public string ParamsSchema => "role: string（baseline|candidate）";
        public bool IsReadOnly => false;

        public async Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string role = (args.Str("role") ?? "").Trim().ToLowerInvariant();
            if (role is not ("baseline" or "candidate"))
                return AgentToolResult.Failure("role 只能是 baseline 或 candidate");

            using var client = new LoopApiClient(timeout: TimeSpan.FromSeconds(60));
            var deadline = DateTime.UtcNow.AddMinutes(90);
            try
            {
                var started = await client.StartEvalAsync(_workspace, role, ct).ConfigureAwait(false);
                if (started == null) return AgentToolResult.Failure("启动评测失败：I 没有返回状态");

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow > deadline)
                        return AgentToolResult.Failure(
                            $"{role} 评测超时（90 分钟）：I 可能重启过，结果没有继续更新；重新启动评测即可");
                    var view = await client.CandidateAsync(_workspace, ct).ConfigureAwait(false);
                    var result = role == "baseline" ? view?.Baseline : view?.Candidate;
                    if (result == null)
                    {
                        await Task.Delay(2000, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (result.State is "done" or "error")
                    {
                        string failed = string.Join("、",
                            result.Tasks.Where(t => !t.Passed).Select(t => t.Id));
                        if (result.State == "error")
                            return AgentToolResult.Failure($"{role} 评测失败：{result.Error}");

                        string text = $"{role} 评测完成：{result.Passed}/{result.Total} 通过"
                                      + (result.Cost is { } cost ? $"（成本 {cost:0.0000}）" : "");
                        if (failed.Length > 0) text += "\n未通过：" + failed;
                        return AgentToolResult.Success(text);
                    }

                    await Task.Delay(3000, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 会话被停：让 I 也停掉这一侧，别在后台继续烧模型调用
                try
                {
                    using var stop = new LoopApiClient();
                    await stop.StopEvalAsync(_workspace, role, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // I 不可达时只能放弃，结果文件会留在 running
                }
                throw;
            }
            catch (Exception ex)
            {
                return AgentToolResult.Failure("评测失败：" + ex.Message);
            }
        }
    }

    public static class EvalTools
    {
        public static IEnumerable<ITool> For(string workspace) => [new RunEvalTool(workspace)];
    }
}
