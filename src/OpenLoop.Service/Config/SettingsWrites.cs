using OpenLoop.Service.Logging;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Config
{
    /// <summary>Web 设置副作用（A/I 共用）：一律经 SettingsMan 补丁写，不整对象覆盖。</summary>
    internal static class SettingsWrites
    {
        private static SettingsScope Scope()
            => BotRuntime.Active ? SettingsScope.ForWorkspace(BotRuntime.Workspace) : SettingsScope.Global;

        private static bool OwnedByWebShell(string what)
        {
            // 只认自己的父壳：别的壳有 Web 不代表它会给这个 A/I 代写设置
            if (string.IsNullOrWhiteSpace(ShellRegistry.WebEndpointOf(Web.PuppetBridge.ParentShellPid))) return false;
            AppLog.Info("活壳 Web 已接管设置写入，跳过：" + what);
            return true;
        }

        public static void RecordRecent(string model)
        {
            if (string.IsNullOrWhiteSpace(model) || BotRuntime.Active) return;
            if (OwnedByWebShell("RecordRecent")) return;
            Apply(SettingsScope.Global, new SettingsPatch().RecordRecent(model), "记最近模型失败");
        }

        public static void SetImageProfile(string profile)
        {
            if (OwnedByWebShell("ImageProfile")) return;
            Apply(Scope(), new SettingsPatch().SetScalar("ImageProfile", profile ?? ""), "保存生图档位失败");
        }

        public static void SetAutoEvolve(bool enabled)
        {
            if (BotRuntime.Active) return;
            if (OwnedByWebShell("AutoEvolve")) return;
            Apply(SettingsScope.Global, new SettingsPatch().SetScalar("AutoEvolve", enabled), "保存自动演进开关失败");
        }

        public static bool SetContextLimit(string model, int limit)
        {
            if (OwnedByWebShell("ContextLimit")) return true;
            var scope = Scope();
            var read = SettingsMan.Read(scope);
            if (!read.Ok)
            {
                AppLog.Warn("写模型上下文上限失败：" + read.Error);
                return false;
            }
            var s = read.Value.Values;
            var props = s.PropsFor(model);
            string key = s.PropsKey(model, s.ProviderFor(model)?.Name);
            if (props == null)
            {
                if (limit <= 0) return true;
                props = new ModelProps { ContextLimit = limit };
            }
            else
            {
                props.ContextLimit = Math.Max(0, limit);
            }
            return Apply(scope, new SettingsPatch().SetKeyed("ModelProps", key, props), "写模型上下文上限失败");
        }

        private static bool Apply(SettingsScope scope, SettingsPatch patch, string what)
        {
            var result = SettingsMan.Update(scope, patch);
            if (result.Ok) return true;
            AppLog.Warn(what + "：" + result.Error);
            return false;
        }
    }
}
