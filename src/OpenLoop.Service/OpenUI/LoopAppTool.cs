using System.Text;
using OpenLoop.Assets;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Config;
using OpenLoop.Service.Web;

namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// agent 侧工具：建/开/迭代 LoopApp。页面 ↔ 会话的双向通道由壳里的消息桥负责，
    /// 这个工具只管「落盘 + 让浏览器显示 + 读回结果」。
    /// </summary>
    public sealed class LoopAppTool : ITool
    {
        private readonly string _workspace;
        private readonly string _owner;
        private readonly ILoopAppHost _host;

        public LoopAppTool(string workspace, string owner, ILoopAppHost host)
        {
            _workspace = workspace ?? "";
            _owner = owner ?? "";
            _host = host;
        }

        public string Name => "LoopApp";

        public string Description =>
            "在壳的内嵌浏览器里即时生成/迭代界面（LoopApp）。create 建目录并复制运行时、open 打开、" +
            "eval 在页面里执行 JS、reload 重新加载（改完文件用这个，不要用 location.reload()）、shot 截图、drain 取页面攒下的事件、" +
            "list 列已有应用、table 直接把 markdown 表格渲染进浏览器（不写盘，最快）。页面用 ui.submit 把数据作为一条用户消息送回本会话；" +
            "任务做完就 close（隐藏页面并收起「网页」标签，实例闲置到点自动销毁）。" +
            "LoopApp 按会话隔离：它操作的是本会话自己的浏览器页面（会话 id 由宿主注入），你写的会话参数会被丢弃并替换成当前会话，任何写法都指不到别的会话的页面——跨会话访问在形状上不可表达，不要尝试、也不要声称能操作其他会话的界面。" +
            "停靠还是独立窗口默认按页面布局自动判定，open 时可用 window 指定；" +
            "独立窗口的默认关法是右上角 X（关窗即销毁页面、释放内存）；也可用 closeKey 指定一个键代劳，别挑 Esc 这类容易误触的。" +
            "同一应用的后续迭代沿用同一个 name（先 list 看已有名字），不要每轮改 slug——改了用户对不上「刚才那个窗口」。" +
            "只在需要用户填表/看表/反复调视觉时用；一次问答用 AskUser。";

        public string ParamsSchema =>
            "action: create|open|eval|reload|shot|drain|state|list|close|undock|dock|interact|table（必填）; " +
            "name: string（应用名，create/open 必填）; title?: string（显示标题）; " +
            "window?: dock|float|auto（open 时生效，默认 auto：按布局自动判定；横版/内容多→float，纵向小表单→dock）; " +
            "closeKey?: string（open/undock 时生效，可选；独立窗口的关闭键，如 Ctrl+W——别用 Esc。按下即关窗并销毁页面）; " +
            "js?: string（eval 必填）; enabled?: bool（interact，默认 true）; " +
            "markdown?: string（table 必填：要渲染的 markdown 表格原文，不写盘、直接注入浏览器展示）";

        public bool IsReadOnly => false;

        public async Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string action = (args.Str("action") ?? "").Trim().ToLowerInvariant();
            string name = args.Str("name")?.Trim();

            try
            {
                switch (action)
                {
                    case "create": return Create(name, args.Str("title"));
                    case "list": return List();
                    case "state": return Ok(await _host.StateAsync(_owner, ct));
                    case "open": return await OpenAppAsync(name, args.Str("window"), args.Str("closeKey"), ct);
                    case "eval":
                        {
                            string js = args.Str("js");
                            if (string.IsNullOrWhiteSpace(js)) return AgentToolResult.Failure("eval 需要 js");
                            return Ok(await _host.EvalAsync(_owner, js, ct));
                        }
                    case "drain":
                        return Ok(await _host.EvalAsync(_owner,
                            "JSON.stringify(window.__openui ? window.__openui.events : [])", ct));
                    case "table":
                        {
                            string md = args.Str("markdown") ?? args.Str("md") ?? args.Str("text");
                            if (string.IsNullOrWhiteSpace(md))
                                return AgentToolResult.Failure("table 需要 markdown（markdown 参数）");
                            return Ok(await _host.TableAsync(_owner, md, args.Str("window"), ct));
                        }
                    case "reload": return Ok(await _host.ReloadAsync(_owner, ct));
                    case "shot":
                        {
                            string shot = await _host.ShotAsync(_owner, ct);
                            // 截图落在工作区里、只回路径：失败时不能说成「完成」
                            return shot.StartsWith("截图失败", StringComparison.Ordinal)
                                ? AgentToolResult.Failure(shot)
                                : Ok(shot);
                        }
                    case "undock": return Ok(await _host.UndockAsync(_owner, args.Str("closeKey"), ct));
                    case "dock": return Ok(await _host.DockAsync(_owner, ct));
                    case "close": return Ok(await _host.CloseAsync(_owner, ct));
                    case "interact": return Ok(await _host.InteractAsync(_owner, args.Str("enabled") != "false", ct));
                    default:
                        return AgentToolResult.Failure(
                            $"未知 action：{action}（create/open/eval/reload/shot/drain/state/list/close/undock/dock/interact）");
                }
            }
            catch (Exception ex)
            {
                return AgentToolResult.Failure("LoopApp 失败：" + ex.Message);
            }
        }

        // 落盘在来源工作区的 .openloop/tmp 下；开发布局里文件工具的根是源码根，两者不同源。
        private const string PathNote =
            "路径说明：以上是绝对路径，可能不在文件工具的根下（OpenLoop 自身开发布局下文件工具按源码根解析），" +
            "读写时直接用这个绝对路径，不要拼相对路径。";

        private AgentToolResult Create(string name, string title)
        {
            if (string.IsNullOrWhiteSpace(name)) return AgentToolResult.Failure("create 需要 name");

            string skill = LoopAppPaths.FindSkill(_workspace, AppSettings.GlobalSkillsPath);
            if (skill == null)
                return AgentToolResult.Failure(
                    "找不到 openui 技能：把它装进技能库（或用 OPENLOOP_OPENUI_SKILL 指向技能目录）");

            string dir = LoopAppPaths.Create(_workspace, _owner, name, skill, title, out string error);
            if (dir == null) return AgentToolResult.Failure(error);

            return AgentToolResult.Success(
                $"已创建：{dir}\n入口：{LoopAppPaths.Url(LoopAppPaths.Target(_owner, name))}\n" +
                "改 index.html / app.js 后用 LoopApp(reload) 重新加载\n\n" + PathNote);
        }

        /// <summary>
        /// 列本工作区的 LoopApp。给出绝对路径：agent 拿到名字之后第一件事就是找文件，
        /// 只给 slug 它会去猜 `.openloop/apps` 之类的路径，白跑好几次 Shell（实测）。
        /// </summary>
        private AgentToolResult List()
        {
            var apps = LoopAppPaths.List(_workspace, _owner);
            if (apps.Count == 0)
                return AgentToolResult.Success(
                    $"还没有 LoopApp。\n落盘根：{LoopAppPaths.SessionRoot(_workspace, _owner)}\n" +
                    "用 LoopApp(create, name) 建一个\n\n" + PathNote);

            var sb = new StringBuilder("本会话的 LoopApp：\n");
            foreach (var app in apps)
                sb.Append("- ").Append(app.Slug).Append("  「").Append(app.Title).Append("」\n")
                  .Append("  目录：").Append(app.Directory).Append('\n')
                  .Append("  改这个：").Append(Path.Combine(app.Directory, "app.js")).Append('\n');
            sb.Append("落盘根：").Append(LoopAppPaths.SessionRoot(_workspace, _owner)).Append("\n\n").Append(PathNote);
            return AgentToolResult.Success(sb.ToString());
        }

        private async Task<AgentToolResult> OpenAppAsync(string name, string window, string closeKey, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(name)) return AgentToolResult.Failure("open 需要 name");
            // 旧布局的目录在第一次打开时迁进本会话目录（迁移是写盘，只在写入口做）
            LoopAppPaths.AdoptLegacy(_workspace, _owner, name);
            string dir = LoopAppPaths.For(_workspace, _owner, name);
            if (!File.Exists(Path.Combine(dir, "index.html")))
                return AgentToolResult.Failure($"还没有这个 LoopApp：{name}（先 create）");
            // 迭代换过 openui 之后，老应用的 runtime/ 还是建它时那份；open 时刷新，页面用技能里的最新样式。
            string skill = LoopAppPaths.FindSkill(_workspace, AppSettings.GlobalSkillsPath);
            if (skill != null) LoopAppPaths.SyncRuntime(dir, skill, out _);
            return Ok(await _host.OpenAsync(_owner, LoopAppPaths.Url(LoopAppPaths.Target(_owner, name)), window, closeKey, ct));
        }

        private static AgentToolResult Ok(string result)
            => AgentToolResult.Success(string.IsNullOrWhiteSpace(result) ? "完成" : result);
    }

    /// <summary>工具暴露：有桌面壳、且工作区里装了 openui 技能时才把 LoopApp 摆给 agent。</summary>
    public static class LoopAppTools
    {
        public static IEnumerable<ITool> For(string workspace, string owner)
        {
            if (string.IsNullOrWhiteSpace(owner)) return [];
            // 没连上壳时不能静默消失：模型只会反复撞「未知工具：LoopApp」，看不到原因。
            if (string.IsNullOrWhiteSpace(PuppetBridge.ShellEndpoint) && PuppetBridge.SelfRole != "shell")
                return [new LoopAppUnavailableTool()];
            string imagesDir = string.IsNullOrWhiteSpace(workspace)
                ? null
                : Path.Combine(workspace, ".openloop", "tmp", "loopapp-shots");
            return [new LoopAppTool(workspace, owner, new ShellLoopAppHost(owner, imagesDir))];
        }
    }

    /// <summary>壳不可达时的占位：保留工具名，调用时明确说清原因，别让模型在「未知工具」上空转。</summary>
    internal sealed class LoopAppUnavailableTool : ITool
    {
        public string Name => "LoopApp";

        public string Description =>
            "当前的 LoopApp 不可用（这个进程没有连上桌面壳）。本会话显示不了页面；请直接用文本回复，或用 AskUser 问用户。";

        public string ParamsSchema => "action: string（必填；此时无论传什么都会返回不可用原因）";

        public bool IsReadOnly => true;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
            => Task.FromResult(AgentToolResult.Failure(
                "LoopApp 不可用：这个进程没有连上桌面壳，内嵌浏览器只存在于桌面壳里。本会话不能显示页面——请直接用文本回复，或用 AskUser 问用户。"));
    }
}
