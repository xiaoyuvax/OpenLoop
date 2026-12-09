using OpenLoop.Service.Bus;
using OpenLoop.Service.Host;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;

namespace OpenLoop.A
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            LogRole.Use("a");
            if (EvalRun.Wants(args)) return EvalRun.Execute(args);

            // Bot 壳拉起 A 时带 --bot-workspace：Web 单会话页据此裁界面（§5.4）。
            // 只影响 /api/capabilities 的返回，不影响会话行为（会话按自己的 mode 走）。
            BotRuntime.Parse(args);

            using var loop = new LoopApiClient();
            using var proxy = new LoopProxyHandler(KeyFile.ReadOrCreate(AppPaths.BusKeyPath));
            var sessions = new WorkerSessionHost(loop: loop);
            // 壳被强杀/崩溃时 A 在 1 秒内跟着退出：退出前把跑着的轮次落一次，别只留 1 分钟粒度的快照
            AppDomain.CurrentDomain.ProcessExit += (_, _) => sessions.PersistRunning();
            AppDomain.CurrentDomain.UnhandledException += (_, _) => sessions.PersistRunning();
            // 本进程的 Worker 会话在自己的留言板上取私信（私信写到 @A，收取全程进程内）
            PeerInbox.Start("a", (id, text, tag) => sessions.EnqueueAuto(id, text, tag));
            string key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            var ui = new WebUiHandler(key);
            using var puppet = new WebPuppet(key);
            puppet.Start();

            // 壳换完 A 会留下「更新 I」的交接单；I 不能换自己，由 A 接手
            _ = LoopUpdater.StartAsync();

            // 环境自足：进程启动先探一次（缺 git、源码过旧、只有本地副本），会话开场据此插宿主提示
            EnvironmentGuide.Warmup();

            return HeadlessHost.Run(BusRoles.A, "127.0.0.1:19180", args, bus =>
            {
                bus.Busy = () => sessions.IsBusy;
                bus.Use(puppet.HandleApi)
                   .Use(proxy.Handle)
                   .Use(new SettingsApiHandler(key).Handle)
                   .Use(new WorkerApiHandler(sessions, key).Handle)
                   .Use(ui.Handle);
            });
        }
    }
}
