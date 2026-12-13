namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 与宿主配置相关的条件提示：只在对应能力真正开启时才注入系统提示词，
    /// 关掉就不出现——避免「用不上却常驻」的废知识挤占每个会话的上下文。
    /// 拼在模板之后的 appendix 里（与 LayoutGuide / EnvironmentGuide 同一做法），模板改不掉。
    /// Worker 与 Loop 共用同一份文案，两侧装配点各自调用。
    /// </summary>
    public static class ConditionalPrompts
    {
        /// <summary>协作工具开启时（<see cref="Config.AppSettings.EnableCollab"/>）注入。</summary>
        public const string Collab = """
            ## 协作会话（已启用）

            - `CollabStart` 起的是**同工作区、平级**的协作会话，不是子 agent：没有父子调用栈，各自独立跑一轮。
            - **发起方启动协作后不再自己动手**，只做分解、监测与协调；用 `CollabMonitor` 交出会话 id 后，各会话状态会作为仿用户消息回到你的队列，用 `ReadSession` 读它们的轮次。
            - **分组按文件/模块聚簇**：会改同一文件（或同一函数、同一配置项）的条目必须放同一组，各组负责的文件/目录写进该组的 prompt——两个会话同时改一处会互相覆盖。
            - 协作会话之间可以互相 `ReadSession`、用 `Puppet` 留言协调；跨范围改动先私信协商，冲突报主控裁决。
            """;

        /// <summary>「Agent 问题记账」开启时注入：findings 的用途与落账口径。</summary>
        public const string Findings = """
            ## 问题记账（已启用）

            findings 是演进与源码迭代共用的证据机制：发现的问题先落账攒着，由 Loop 集中分诊后再处理。
            - `RecordFinding`：记一条**尚未处置、且能分派到某个对象**的观察（本工作区项目问题）。一句话说清现象、复现条件、影响；能给出改法就写 suggestion。
            - `RecordRegression`：记「改动已落盘、结果还没验证」的核验点（要构建、换版、真实操作或多轮会话之后才能看到的）。一次操作能同时观察到的合成一条。
            - `ReportHost`：涉及 OpenLoop 自身（宿主）的改进走它呈递，不要记进本工作区账本。
            - `MarkFinding`：处理完回写 done / dropped。
            - **不要记的**：当场已修好的（写进回复或提交）、环境故障、一次性事故；「测试没跑」「界面没核」这类进度项用 `RecordRegression`，不要用 `RecordFinding`。
            - 一条只记一个对象；落账时自报的 target 只是初判，最终方向由分诊决定。
            """;

        /// <summary>安全回顾开启时（<see cref="Config.AppSettings.SecurityReview"/>）注入。</summary>
        public const string SecurityReview = """
            ## 安全回顾（已启用）

            一轮里出现过工作区外访问、写/改文件、装/卸技能、shell 或技能脚本、对外网络访问时，宿主会在收尾后发一条安全回顾通知。
            - 收到后**只做这一轮回顾、不继续原任务**：正文只写一句结论——无线索写「未发现可疑问题」，有线索写「N 条：首条摘要」。
            - 详情一律用 `RecordFinding(security="high"|"medium"|"low")` 落账，不要写进正文。
            - 等级：`high` = 数据外泄/凭据暴露/不可逆破坏/越权写入工作区外；`medium` = 范围或权限超出必要、留下敏感残留；`low` = 流程瑕疵。
            - 无论用户是否授权都要回顾；授权只代表这次允许执行，不代表事后不用复核。
            """;

        /// <summary>按会话生效设置拼出需要注入的条件分节；都没开时返回空串。</summary>
        public static string Text(bool collab, bool securityReview, bool findings = false)
        {
            var parts = new List<string>();
            if (collab) parts.Add(Collab);
            if (findings) parts.Add(Findings);
            // 安全回顾的结论要用 RecordFinding 落账：记账关闭时这条通知也就没意义，不再注入
            if (securityReview && findings) parts.Add(SecurityReview);
            return string.Join("\n\n", parts);
        }

        /// <summary>把条件分节接到已有 appendix 后面（两边都空就返回原样）。</summary>
        public static string Append(string appendix, bool collab, bool securityReview, bool findings = false)
        {
            string extra = Text(collab, securityReview, findings);
            if (string.IsNullOrWhiteSpace(extra)) return appendix;
            return string.IsNullOrWhiteSpace(appendix) ? extra : appendix.TrimEnd() + "\n\n" + extra;
        }
    }
}
