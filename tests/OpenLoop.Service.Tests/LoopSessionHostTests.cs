using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// LoopSessionHost 的可测面（不调真实模型）：会话生命周期、队列、审批 prompts、协作落盘。
    /// 与 WorkerSessionHostTests 同口径；涉及真实推理的路径不在单测范围。
    /// </summary>
    [Collection("chat-index")]
    public class LoopSessionHostTests : IDisposable
    {
        private readonly string _workspace =
            Path.Combine(Path.GetTempPath(), "openloop-loop-host-" + Guid.NewGuid().ToString("N")[..8]);
        private readonly LoopSessionHost _host = new();

        public LoopSessionHostTests()
        {
            // 与其他会话宿主测试同一隔离口径：chats 根指到独立临时目录，防止并发污染索引
            Directory.CreateDirectory(_workspace);
        }

        public void Dispose()
        {
            try { Directory.Delete(_workspace, true); } catch { /* 临时目录清理失败不挡测试 */ }
        }

        private Func<AppSettings> Settings => () => new AppSettings { EnableCollab = true, AutoApprove = true };

        [Fact]
        public void Create_GeneratesLoopPrefixedId_AndListsFromIndex()
        {
            var snapshot = _host.Create(_workspace, "m1", "low", Settings, id: "loop-test01");
            Assert.Equal("loop-test01", snapshot.Id);
            Assert.Equal(_workspace, snapshot.Workspace);
            Assert.True(snapshot.Live);

            // 空会话不落对话文件；List 只回内存里的这条
            var rows = _host.List();
            Assert.Contains(rows, r => r.Id == "loop-test01");
        }

        [Fact]
        public void SetModel_UpdatesSnapshotRevision()
        {
            var snapshot = _host.Create(_workspace, "m1", "", Settings, id: "loop-test02");
            int before = snapshot.Revision;

            Assert.True(_host.SetModel("loop-test02", "m2", "high"));
            var after = _host.Get("loop-test02");
            Assert.Equal("m2", after.Model);
            Assert.Equal("high", after.Effort);
            Assert.True(after.Revision > before);
        }

        [Fact]
        public void Send_WhenIdle_NoPending_AndStateTurnsNonIdle()
        {
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test03");
            // 没有 reasoner 配置：开轮会失败收尾（error），但队列不应留东西
            Assert.True(_host.Send("loop-test03", "task", "你好"));

            // 空闲时直接开跑：Send 返回后立即取快照，pending 为空
            var snapshot = _host.Get("loop-test03");
            Assert.NotNull(snapshot);
            Assert.Empty(snapshot.Pending);
            Assert.Single(snapshot.Turns);
        }

        [Fact]
        public void Send_NoticeKind_RejectsAttachmentsOnly()
        {
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test04");
            // 宿主消息不带附件：只有附件没有正文 → 拒绝
            Assert.False(_host.Send("loop-test04", "task", "", noticeKind: "host",
                attachments: ["a.txt"]));
        }

        [Fact]
        public void EnqueueAuto_Does_Not_Restart_Stopped_Session()
        {
            // 用户 Stop 之后（Paused=true），agent 自动插的消息不能把会话重新拉起来：
            // Loop 会话同工作区互相发私信/协作汇报时，这条路径曾让「已停止」的会话
            // 过一会儿又变成 running，壳据此把旧模型钉在详情页上、切模型看起来不生效。
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test05a");
            _host.Send("loop-test05a", "task", "先跑一轮");
            _host.Stop("loop-test05a");

            Assert.True(_host.EnqueueAuto("loop-test05a", "协作提示：别人发的私信", "collab"));

            var snapshot = _host.Get("loop-test05a");
            Assert.True(snapshot.Paused);
            // 消息留在队列里等新的用户输入，且没有因此开出一轮新的
            Assert.Single(snapshot.Pending);
            Assert.Single(snapshot.Turns);
        }

        /// <summary>
        /// 自动插入的提示不算用户动作：免费额度自愈拿 UserEpoch 判「用户动过会话」，
        /// 协作监测心跳每两分钟插一条，涨了就会把正等 ConnMan 换节点的恢复直接取消，
        /// 表现是「节点已就绪但会话没收到继续」（2026-12-17 实测）。
        /// </summary>
        [Fact]
        public void EnqueueAuto_Does_Not_Count_As_User_Action()
        {
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test05b");
            _host.Send("loop-test05b", "task", "先跑一轮");
            _host.Stop("loop-test05b");

            int? epoch = _host.UserEpochOf("loop-test05b");
            Assert.NotNull(epoch);

            Assert.True(_host.EnqueueAuto("loop-test05b", "协作提示：别人发的私信", "collab"));
            Assert.Equal(epoch, _host.UserEpochOf("loop-test05b"));
        }

        [Fact]
        public void Stop_And_Interrupt_Toggle()
        {
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test05");
            Assert.True(_host.Stop("loop-test05"));
            Assert.True(_host.Interrupt("loop-test05", on: true));
            Assert.True(_host.Interrupt("loop-test05", on: false));
            // 不存在的会话一律 false
            Assert.False(_host.Stop("loop-nothing"));
        }

        [Fact]
        public void Truncate_EmptySession_Noop_True()
        {
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test06");
            // keep == turns.Count(0) 直接返回 true，不改历史
            Assert.True(_host.Truncate("loop-test06", 0));
        }

        [Fact]
        public void EnqueueAuto_UnknownSession_ReturnsFalse()
        {
            Assert.False(_host.EnqueueAuto("loop-nothing", "hello", "collab"));
        }

        [Fact]
        public void EnqueueAuto_BoardShortId_ResolvesToSessionId()
        {
            // 留言板身份剥掉了 "loop-" 前缀（I-loop-test08 → I-test08）：私信投递拿短 id 也要能对上会话
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test08");
            Assert.True(_host.EnqueueAuto("test08", "私信正文", "mention"));
            var snapshot = _host.Get("loop-test08");
            Assert.Single(snapshot.Turns);
            Assert.True(snapshot.Turns[0].Notice);
        }

        [Fact]
        public void ReadSession_LoopPrefixed_And_BoardPrefixes_Resolve_To_Same_Session()
        {
            // 会话 id 已迁 I- 形态后，旧 loop- 前缀 / 板身份 / 裸短 id 三种写法都要命中同一会话：
            // loop-<短id> 曾解析不到（只剥 I-/A-、不剥 loop-），I- 形态会话用旧 loop- 写法直接 404（F-4609a2f3）。
            _host.Create(_workspace, "m1", "", Settings, id: "loop-rdinit");
            _host.Create(_workspace, "m1", "", Settings, id: "loop-rd01");   // 旧形态会话
            _host.Create(_workspace, "m1", "", Settings, id: "I-rd02");     // 新形态会话

            // 无参列出：两个会话都登记在表里
            string listing = _host.ReadSession("loop-rdinit", "", 0, 1, 0, 10, null);
            Assert.Contains("loop-rd01", listing);
            Assert.Contains("I-rd02", listing);

            // 旧形态会话：板身份（I- 前缀）与裸短 id 都能查到
            Assert.DoesNotContain("没有找到会话", _host.ReadSession("loop-rdinit", "I-rd01", 0, 1, 0, 10, null));
            Assert.DoesNotContain("没有找到会话", _host.ReadSession("loop-rdinit", "rd01", 0, 1, 0, 10, null));

            // 新形态会话：旧 loop- 前缀（曾变 loop-I-… 永不命中）与裸短 id 都能查到
            Assert.DoesNotContain("没有找到会话", _host.ReadSession("loop-rdinit", "loop-rd02", 0, 1, 0, 10, null));
            Assert.DoesNotContain("没有找到会话", _host.ReadSession("loop-rdinit", "rd02", 0, 1, 0, 10, null));
        }

        [Fact]
        public void ReadSession_Reads_Initiators_Own_Turns()
        {
            // 上下文被压缩丢掉（「较早的对话已省略」）后只剩这条路能读回任务：
            // 发起方自己的会话也要按 id / 裸短 id 查得到（此前被排除在列表外，只回「没有找到会话」）。
            _host.Create(_workspace, "m1", "", Settings, id: "loop-self01");
            _host.Send("loop-self01", "task", "核对 Puppet 核验卡点");

            string byId = _host.ReadSession("loop-self01", "loop-self01", 0, 1, 0, 10, null);
            Assert.DoesNotContain("没有找到会话", byId);
            Assert.Contains("核对 Puppet 核验卡点", byId);

            string byShort = _host.ReadSession("loop-self01", "self01", 0, 1, 0, 10, null);
            Assert.DoesNotContain("没有找到会话", byShort);
            Assert.Contains("核对 Puppet 核验卡点", byShort);

            // 模型记不住自己的 id 时写 self：与按 id 读同一份结果
            string bySelf = _host.ReadSession("loop-self01", "self", 0, 1, 0, 10, null);
            Assert.DoesNotContain("没有找到会话", bySelf);
            Assert.Contains("核对 Puppet 核验卡点", bySelf);
        }

        [Fact]
        public void Remove_DropsSession()
        {
            _host.Create(_workspace, "m1", "", Settings, id: "loop-test07");
            Assert.True(_host.Remove("loop-test07"));
            Assert.Null(_host.Get("loop-test07"));
            Assert.False(_host.Remove("loop-test07"));
        }

        [Fact]
        public void StartCollab_CreatesPeerSessions_WithInitiatorModel()
        {
            var initiator = _host.Create(_workspace, "m-init", "high", Settings, id: "loop-init01");
            Assert.NotNull(initiator);

            string report = _host.StartCollab("loop-init01",
            [
                new OpenLoop.Service.Worker.CollabTask { Title = "A", Prompt = "做 A" },
                new OpenLoop.Service.Worker.CollabTask { Title = "B", Prompt = "做 B" }
            ]);

            Assert.Contains("已启动 2 个协作会话", report);

            // 协作会话沿用发起方模型与强度（CollabTask 无 Model 字段，两侧同口径）
            var rows = _host.List();
            var kids = rows.Where(r => r.Id != "loop-init01" && r.Parent == "loop-init01").ToList();
            Assert.Equal(2, kids.Count);
            Assert.All(kids, k =>
            {
                Assert.Equal("m-init", k.Model);
                Assert.Equal("high", k.Effort);
            });

            // 首条任务是宿主拼的（发起方 agent 只是触发）：落成协作提示，不冒充用户输入
            Assert.All(kids, k =>
            {
                var turn = Assert.Single(_host.Get(k.Id).Turns);
                Assert.True(turn.Notice);
                Assert.Equal("collab", turn.NoticeKind);
            });

            // 协作会话一起就有 loops.json 登记（壳的 [Loop] 列表读它）：不等第一轮落盘才看得见
            var ledger = LoopSessionHost.LoopLedgerList()
                .Where(l => l.Title is "A" or "B"
                            && string.Equals(Path.GetFullPath(l.Workspace), Path.GetFullPath(_workspace),
                                StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.Equal(2, ledger.Count);
            Assert.All(ledger, l => Assert.Contains(l.Id, kids.Select(k => k.Id)));
        }

        [Fact]
        public void ReadSession_Finds_Worker_Session_From_Injected_Source()
        {
            // /complain 的来源会话跑在 A：本宿主的会话表里没有它，得经注入的数据源读（F-73bb7db9）
            var host = new LoopSessionHost
            {
                WorkerSessions = new StubWorkerSessions
                {
                    Rows = [new WorkerSessionSnapshot
                    {
                        Id = "w-src01", Workspace = _workspace, Title = "发布并核对产物",
                        State = WorkerSessionHost.Running, Live = true
                    }],
                    Full = new Dictionary<string, WorkerSessionSnapshot>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["w-src01"] = new WorkerSessionSnapshot
                        {
                            Id = "w-src01", Workspace = _workspace, Title = "发布并核对产物",
                            State = WorkerSessionHost.Running, Live = true,
                            Turns = [new WorkerTurn { User = "后台回调怎么来的", Assistant = "正在查" }]
                        }
                    }
                }
            };
            host.Create(_workspace, "m1", "", Settings, id: "loop-src01");

            string text = host.ReadSession("loop-src01", "发布并核对产物", 0, 1, 0, 10, null);

            Assert.Contains("运行中", text);
            Assert.Contains("后台回调怎么来的", text);
        }

        [Fact]
        public void ReadSession_Resolves_Worker_Session_By_Bare_Id_When_Its_Id_Keeps_The_Prefix()
        {
            // 2026-12-10 实测：/complain 的反馈里写「源会话 id：A-59f5f8d5」，LoopSessionHost 先 Bare 成 59f5f8d5
            // 再交给 WorkerSessionReader，而 A 里的会话 id 仍带 A- 前缀 —— 按 id 查直接报「没有找到会话」。
            var host = new LoopSessionHost
            {
                WorkerSessions = new StubWorkerSessions
                {
                    Rows = [new WorkerSessionSnapshot
                    {
                        Id = "A-w-prefix", Workspace = _workspace, Title = "旁路",
                        State = WorkerSessionHost.Idle, Live = true
                    }],
                    Full = new Dictionary<string, WorkerSessionSnapshot>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["A-w-prefix"] = new WorkerSessionSnapshot
                        {
                            Id = "A-w-prefix", Workspace = _workspace, Title = "旁路",
                            State = WorkerSessionHost.Idle, Live = true,
                            Turns = [new WorkerTurn { User = "列一下当前目录" }]
                        }
                    }
                }
            };
            host.Create(_workspace, "m1", "", Settings, id: "loop-src02");

            string text = host.ReadSession("loop-src02", "A-w-prefix", 0, 1, 0, 10, null);

            Assert.DoesNotContain("没有找到会话", text);
            Assert.Contains("列一下当前目录", text);
        }

        private sealed class StubWorkerSessions : IWorkerSessionSource
        {
            public IReadOnlyList<WorkerSessionSnapshot> Rows { get; init; } = [];
            public Dictionary<string, WorkerSessionSnapshot> Full { get; init; } =
                new(StringComparer.OrdinalIgnoreCase);

            public IReadOnlyList<WorkerSessionSnapshot> List() => Rows;
            public WorkerSessionSnapshot Get(string id)
                => Full.TryGetValue(id ?? "", out var snapshot) ? snapshot : null;

            /// <summary>没有按轮窗口：模拟老版本 A，Loop 侧退回整份快照。</summary>
            public string ReadTurns(string id, int offset, int step, int count, int steps, string query) => null;
        }

        [Fact]
        public async Task Compact_Replaces_the_last_turn_transcript()
        {
            // /compact 在 I 侧做：壳内本地运行时退役后，压缩必须落在会话宿主的轮次上。
            // 历史从对话文件读回来（不跑模型），摘要用注入的假实现。
            OpenLoop.Service.Storage.ChatHistory.Write(_workspace, "loop-cmp01",
            [
                new OpenLoop.Service.Storage.ChatEntry { User = "第一轮问题", Assistant = "第一轮回答" },
                new OpenLoop.Service.Storage.ChatEntry { User = "第二轮问题", Assistant = "第二轮回答" }
            ]);
            var host = new LoopSessionHost((_, _) => Task.FromResult(new List<LlmMessage>
            {
                new("user", OpenLoop.Core.Agent.AgentContext.SummaryPrefix + "摘要：之前的对话"),
                new("assistant", "好的")
            }));
            host.Create(_workspace, "m1", "", Settings, id: "loop-cmp01");

            var result = await host.Compact("loop-cmp01");

            Assert.NotNull(result);
            Assert.True(result.Ok, result.Error);
            Assert.Equal(OpenLoop.Core.Agent.AgentContext.SummaryPrefix + "摘要：之前的对话",
                result.Messages[0].Content);
            // 压缩后的 transcript 挂回宿主会话：下一轮 BuildHistory 以它为准
            var entry = OpenLoop.Service.Storage.ChatHistory.Read(_workspace, "loop-cmp01")[^1];
            Assert.Contains("摘要：之前的对话", entry.Messages?[0].Content ?? "");
            // 同时记一条宿主消息：首行占用、折叠区里是摘要（手动与自动压缩同一形态）
            var note = Assert.Single(entry.Notes);
            Assert.Equal("compact", note.Kind);
            Assert.EndsWith("tokens", note.Text.Split('\n')[0]);
            Assert.Contains("摘要：之前的对话", note.Text);
        }

        [Fact]
        public void MonitorCollab_PersistsSidecar_AndResumesAfterRecreate()
        {
            var initiator = _host.Create(_workspace, "m1", "", Settings, id: "loop-init02");
            _host.StartCollab("loop-init02", [new OpenLoop.Service.Worker.CollabTask { Title = "C", Prompt = "做 C" }]);

            string report = _host.MonitorCollab("loop-init02", null);
            Assert.Contains("已开始监测 1 个会话", report);

            // sidecar 落盘
            var watch = OpenLoop.Service.Worker.CollabSidecar.Load(_workspace, "loop-init02");
            Assert.NotNull(watch);
            Assert.Single(watch.Sessions);

            // I 重启（宿主重建）后发起方会话再 Create，探活接管接着盯
            var host2 = new LoopSessionHost();
            host2.Create(_workspace, "m1", "", Settings, id: "loop-init02");
            // ResumeCollab 在 Create 内部触发；不抛异常即接管成功（监测循环在后台）
            Assert.NotNull(host2.Get("loop-init02"));
        }

        [Fact]
        public void MonitorCollab_Resume_Rebuilds_Sessions_From_History()
        {
            // I 重启后协作会话只在落盘历史与衍生关系里，新宿主的内存是空的。
            // resume（含显式 sessions）要立刻把它们建回来，否则壳的会话列表与「还有几个在跑」都是空的，
            // 要等下一个轮询间隔才由 Tail 补上——用户看到的正是「视图没重建」（F-d31b9d5b）。
            string peer = AgentIdentity.IdFor("I", "resume01");
            ChatHistory.Write(_workspace, peer,
            [
                new ChatEntry { User = "做活", Assistant = "做完了" }
            ]);
            SessionLineage.Link(new SessionLink
            {
                Id = peer, Role = "loop", Workspace = _workspace,
                SourceId = "loop-init03", SourceRole = "loop", SourceWorkspace = _workspace,
                Purpose = SessionLineage.Collab
            });

            var host = new LoopSessionHost();
            host.Create(_workspace, "m1", "", Settings, id: "loop-init03");
            Assert.Null(host.Get(peer));

            host.MonitorCollab("loop-init03", [peer], resume: true);

            Assert.NotNull(host.Get(peer));
        }

        [Fact]
        public void ActiveSkills_Takes_Skills_From_The_Activation_Set()
        {
            // 回归：Loop 曾经用 Active(null, null, …) 取技能，激活集里启用的技能对 Loop 全部不可见——
            // Loop 拿得到 LoopApp 工具，却看不到 openui 的用法（2026-11-29 实测）。
            string skillsRoot = Path.Combine(_workspace, ".openloop", "skills", "demo");
            Directory.CreateDirectory(skillsRoot);
            File.WriteAllText(Path.Combine(skillsRoot, "SKILL.md"),
                "---\nname: demo-skill\ndescription: 做演示\n---\n# 正文", new System.Text.UTF8Encoding(false));

            var ledger = OpenLoop.Core.Store.Ledger.Open(_workspace);
            ledger.EnsureInitialized();
            var catalog = OpenLoop.Core.Skills.SkillCatalog.Load(_workspace);
            OpenLoop.Core.Skills.SkillCatalog.RegisterFeatures(ledger, catalog);

            var feature = Assert.Single(ledger.Features(), f => f.Kind == "skill");
            var activation = ledger.Activate(
                [.. ledger.Current.Features, new OpenLoop.Core.Store.FeatureRef { Id = feature.Id }],
                "test", "enable skill");
            var payload = new OpenLoop.Service.Loop.ActivationPayload
            {
                Activation = activation,
                Features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal)
            };

            var active = LoopSessionHost.ActiveSkills(payload, catalog, null, out var problems);

            Assert.Empty(problems);
            Assert.Contains(active, s => s.Name == "demo-skill");
        }

        [Fact]
        public void ActiveSkills_Without_Activation_Keeps_Only_Builtins()
        {
            var catalog = OpenLoop.Core.Skills.SkillCatalog.Load(_workspace);

            var active = LoopSessionHost.ActiveSkills(null, catalog, null, out var problems);

            Assert.Empty(problems);
            Assert.DoesNotContain(active, s => s.Name == "demo-skill");
            // 只剩内置技能：不依赖 zcurl 是否在 PATH / 中文环境，避免这条断言在别的机器上飘
            Assert.All(active, s => Assert.StartsWith("builtin/", s.Source ?? ""));
        }
    }
}
