using System;
using Puppet.Core.Web;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Web;

namespace OpenLoop.Service.Host
{
    /// <summary>
    /// A/I 共用的进程启动骨架：日志角色、bus key、Web UI、进程内 Puppet、私信收取与环境探测。
    /// 角色只做自己特有的会话装配与 handler 注册，公共部分在这里一次做齐，避免两端各抄一遍。
    /// </summary>
    public sealed class HeadlessStartup : IDisposable
    {
        private readonly WebPuppet _puppet;
        private Func<string, string, string, bool> _deliver;

        /// <param name="role">角色常量（a / i）。</param>
        /// <param name="deliver">
        /// 私信投递：交给角色的会话宿主 EnqueueAuto，返回是否接纳。可为 null（会话宿主尚未建好时），
        /// 之后用 <see cref="SetDeliver"/> 补挂；私信 pumping 每拍现取，不会因迟到而丢。
        /// </param>
        public HeadlessStartup(string role, Func<string, string, string, bool> deliver)
        {
            LogRole.Use(role);

            Key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            Ui = new WebUiHandler(Key);
            _puppet = new WebPuppet(Key);
            _puppet.Start();

            _deliver = deliver;
            PeerInbox.Start(role, (id, text, tag) => _deliver?.Invoke(id, text, tag) == true);

            EnvironmentGuide.Warmup();
        }

        /// <summary>会话宿主建好后补挂私信投递（I 的 LoopService 装配晚于日志初始化）。</summary>
        public void SetDeliver(Func<string, string, string, bool> deliver) => _deliver = deliver;

        /// <summary>bus key（公共 handler 与角色 handler 共用，全程只读一次）。</summary>
        public string Key { get; }

        private WebUiHandler Ui { get; }

        /// <summary>/agent/* 等 Puppet 端点，注册在角色 handler 之前。</summary>
        public Func<WebRequest, bool> PuppetHandle => _puppet.HandleApi;

        /// <summary>公共设置端点（与角色无关），两端都注册。</summary>
        public Func<WebRequest, bool> SettingsHandle => new SettingsApiHandler(Key).Handle;

        /// <summary>把公共中间件按固定顺序挂到 bus：Puppet → 角色特有 → 设置 → Web UI。</summary>
        public BusHost UseCommon(BusHost bus, params Func<WebRequest, bool>[] roleHandlers)
        {
            bus.Use(PuppetHandle);
            if (roleHandlers != null)
                foreach (var handler in roleHandlers) bus.Use(handler);
            bus.Use(SettingsHandle).Use(Ui.Handle);
            return bus;
        }

        public void Dispose()
        {
            _puppet.Dispose();
        }
    }
}
