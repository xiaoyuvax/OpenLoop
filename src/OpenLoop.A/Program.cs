using OpenLoop.Service.Bus;
using OpenLoop.Service.Host;
using OpenLoop.Service.Source;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;

namespace OpenLoop.A
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (EvalRun.Wants(args)) return EvalRun.Execute(args);
            if (HeadlessHost.IsManageCommand(args))
                return HeadlessHost.Run(BusRoles.A, "127.0.0.1:19180", args);

            // Bot 壳拉起 A 时带 --bot-workspace：Web 单会话页据此裁界面（§5.4）。
            // 只影响 /api/capabilities 的返回，不影响会话行为（会话按自己的 mode 走）。
            BotRuntime.Parse(args);

            using var loop = new LoopApiClient();
            var sessions = new WorkerSessionHost(loop: loop);
            // 壳被强杀/崩溃时 A 在 1 秒内跟着退出：退出前把跑着的轮次落一次，别只留 1 分钟粒度的快照
            AppDomain.CurrentDomain.ProcessExit += (_, _) => sessions.PersistRunning();
            AppDomain.CurrentDomain.UnhandledException += (_, _) => sessions.PersistRunning();

            using var startup = new HeadlessStartup(BusRoles.A,
                (id, text, tag) => sessions.EnqueueAuto(id, text, tag));
            using var proxy = new LoopProxyHandler(startup.Key);

            // 壳换完 A 会留下「更新 I」的交接单；I 不能换自己，由 A 接手
            _ = LoopUpdater.StartAsync();

            return HeadlessHost.Run(BusRoles.A, "127.0.0.1:19180", args, bus =>
            {
                bus.Busy = () => sessions.IsBusy;
                startup.UseCommon(bus,
                    proxy.Handle,
                    new WorkerApiHandler(sessions, startup.Key).Handle);
            });
        }
    }
}
