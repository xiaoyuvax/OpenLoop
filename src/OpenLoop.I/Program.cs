using OpenLoop.Service.Bus;
using OpenLoop.Service.Host;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Web;

namespace OpenLoop.I
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            LogRole.Use("i");
            var loop = new LoopService();
            var iteration = new IterationService();
            loop.Iteration = iteration;
            // 自动迭代：启动就先看一次源码攒了多少提交（壳起来后读这份判据）
            _ = Task.Run(() => iteration.RefreshAutoIterateAsync());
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
            // 自动核验要起可见的核验 Loop 会话：把会话宿主挂给 LoopService
            loop.Sessions = sessions;
            // 本进程的 Loop 会话在自己的留言板上取私信（私信写到 @I，收取全程进程内）
            PeerInbox.Start("i", (id, text, tag) => sessions.EnqueueAuto(id, text, tag));

            // 环境自足：进程启动先探一次（缺 git、源码过旧、只有本地副本），会话开场据此插宿主提示
            OpenLoop.Service.Source.EnvironmentGuide.Warmup();

            string key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            var ui = new WebUiHandler(key);
            using var puppet = new WebPuppet(key);
            puppet.Start();

            return HeadlessHost.Run(BusRoles.I, "127.0.0.1:19181", args, bus =>
            {
                bus.Busy = () => loop.IsBusy || sessions.IsBusy;
                bus.Use(puppet.HandleApi)
                   .Use(new SettingsApiHandler(key).Handle)
                   .Use(new LoopApiHandler(loop, iteration, key, sessions).Handle)
                   .Use(ui.Handle);
            });
        }
    }
}
