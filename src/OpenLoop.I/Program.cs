using OpenLoop.Service.Bus;
using OpenLoop.Service.Host;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Web;

namespace OpenLoop.I
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (HeadlessHost.IsManageCommand(args))
                return HeadlessHost.Run(BusRoles.I, "127.0.0.1:19181", args);

            using var startup = new HeadlessStartup(BusRoles.I, deliver: null);

            var loop = new LoopService();
            var iteration = new IterationService();
            loop.Iteration = iteration;
            // 自动迭代：启动就先看一次源码攒了多少提交（壳起来后读这份判据）
            _ = Task.Run(() => iteration.RefreshAutoIterateAsync());
            // 评测快照清理（§6.2）：启动时对默认工作区跑一次（后台、节流；不占启动路径）
            _ = Task.Run(() =>
            {
                try
                {
                    string workspace = OpenLoop.Service.Source.LoopScope.SourceRoot;
                    if (!string.IsNullOrWhiteSpace(workspace))
                        OpenLoop.Service.Eval.EvalCleanup.RunThrottled(workspace);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("启动时评测快照清理失败：" + ex.Message);
                }
            });
            // 共享投递箱：Bot / 成品部署报上来的宿主观察，启动时并入 OpenLoop 自身工作区账本
            _ = Task.Run(() =>
            {
                try
                {
                    int merged = loop.DrainHostInbox(OpenLoop.Service.Source.LoopScope.SourceRoot);
                    if (merged > 0) AppLog.Info($"启动时并入投递箱 {merged} 条宿主观察");
                }
                catch (Exception ex)
                {
                    AppLog.Warn("启动时并入投递箱失败：" + ex.Message);
                }
            });

            // Loop 会话宿主：会话表与轮次循环跑在 I 里，壳与网页都只是轮询视图（与 A 的 WorkerSessionHost 对称）
            // ReadSession 要能找到跑在 A 里的 Worker 会话（/complain 的来源会话）：A 内存优先，A 不在线退回磁盘索引
            var sessions = new LoopSessionHost
            {
                Loop = loop,
                WorkerSessions = new WorkerApiSessionSource()
            };
            // 快照清理按引用保留内存中活动会话的 Checkpoint（F-5540e2be）：这里没有构造函数可挂，走属性
            OpenLoop.Service.Eval.EvalCleanup.RegisterMemoryCheckpoints(sessions, sessions.ActiveCheckpoints);
            // 自动核验要起可见的核验 Loop 会话：把会话宿主挂给 LoopService
            loop.Sessions = sessions;
            startup.SetDeliver((id, text, tag) => sessions.EnqueueAuto(id, text, tag));

            // 壳换 I 时会杀掉本进程：退出前把跑着的轮次落一次，别只留 1 分钟粒度的快照（对称 A 的钩子）
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { sessions.PersistRunning(); } catch { } };
            AppDomain.CurrentDomain.UnhandledException += (_, _) => { try { sessions.PersistRunning(); } catch { } };

            return HeadlessHost.Run(BusRoles.I, "127.0.0.1:19181", args, bus =>
            {
                bus.Busy = () => loop.IsBusy || sessions.IsBusy;
                startup.UseCommon(bus,
                    new LoopApiHandler(loop, iteration, startup.Key, sessions).Handle);
            });
        }
    }
}
