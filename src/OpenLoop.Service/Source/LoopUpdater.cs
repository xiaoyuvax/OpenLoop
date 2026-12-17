using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// A 启动后的交接：壳在换 A 之前写下「更新 I」的请求，A 起来后负责发布、登记并重启 I。
    /// I 不能换自己，只能由 A 代劳；换成没换成以「新 pid 报到」为准。
    /// </summary>
    public static class LoopUpdater
    {
        public static Task StartAsync() => Task.Run(async () =>
        {
            var (version, sourceTree, publishMode, present) = IterationRunner.TakeLoopUpdate();
            if (!present) return;

            await Task.Delay(3000);   // 等 A 自己的 bus / runtime 文件就位
            try
            {
                // 交接单在结果写出前不删：A 上次在发布途中被杀，这次会重放。I 已经是目标版本就别再发一遍
                // （重复发布 + 重启 I 会把用户正跑着的 Loop 轮打断一次）。
                string running = IterationRunner.RoleVersion(BusRoles.I);
                if (SourceSync.SameVersion(running, version))
                {
                    IterationRunner.WriteLoopResult(
                        new Iteration.Step("update i", true, $"I 已是 {version}，跳过重复发布"), version);
                    return;
                }

                var publish = await Iteration.PublishAsync(BusRoles.I, version, publishMode);
                if (!publish.Ok)
                {
                    IterationRunner.WriteLoopResult(publish, version);
                    return;
                }
                Iteration.PinSource(publish.Detail, BusRoles.I, version, sourceTree);

                var stage = await Iteration.StageAsync(BusRoles.I, publish.Detail, version,
                    Iteration.NormalizeMode(publishMode));
                if (!stage.Ok)
                {
                    IterationRunner.WriteLoopResult(stage, version);
                    return;
                }

                int previousPid = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.I))?.Pid ?? 0;
                // 换 I 是用户发起的迭代流程在收尾，I 有会话在跑是常态：force 绕过忙闲，不然后台 Loop 会话会让整轮迭代永远卡死
                var restart = await Iteration.RestartAsync(BusRoles.I, force: true);
                if (!restart.Ok)
                {
                    IterationRunner.WriteLoopResult(restart, version);
                    return;
                }

                var back = await IterationRunner.WaitRestartedAsync(
                    BusRoles.I, previousPid, TimeSpan.FromSeconds(45), version: version);
                IterationRunner.WriteLoopResult(
                    back.Ok
                        ? new Iteration.Step("update i", true, $"已登记并重启 I（{back.Detail}）：{publish.Detail}")
                        : back,
                    version);
            }
            catch (Exception ex)
            {
                IterationRunner.WriteLoopResult(new Iteration.Step("update i", false, ex.Message), version);
            }
        });
    }
}
