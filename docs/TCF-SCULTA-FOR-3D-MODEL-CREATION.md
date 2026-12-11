# TCF glTF 类型 3D 文件创作 —— 研究结论

## 1. 结论先行

- 安装完成（sculta 已接入 OpenLoop：全局技能 + MCP 服务端均已启用，本会话可直接用 eval/inspect/tx/export 四个工具）。
- **TCF glTF 创作面 = Sculta（生成/改 .glb 资产） + TCF 目标面板（雕塑 .glb 的节点与材质）**。
  - Sculta 负责「建模几何」：用 Sculta-Pipe 声明式画图元、布尔、倒角、壳、齿轮、螺纹等，`eval --out x.glb` 一次性产出 watertight 网格（strict 校验，WT=ok NM=0）与材质（PBR，导出进 .glb）。
  - TCF 面板（`/tcf x.glb` / `TargetOpen kind=file path=x.glb`）负责「雕塑已有模型」：预览用 three.js（OrbitControls 拖拽缩放），覆盖层 sidecar（`.openloop/tcf/`）里改节点 TRS/可见性、材质颜色/不透明度/线框、相机取景与背景；**只写覆盖层，.glb 资产本身不改**。
  - 当前分工的短板：TCF 面板**不能直接创建/修改几何**（覆盖层只动节点变换与材质，不烘焙回 .glb）——这是设计明确「不做」（GLTFExporter 留待以后）。所以「从零创作」必须先用 Sculta 建模，再把产物交给 TCF 雕塑。

## 2. 安装了什么、怎么装

### 2.1 引擎本体
- npm 全局装 `sculta-3d@0.4.6`（纯 WASM，`C:\Users\Xiaoyu\AppData\Roaming\npm\node_modules\sculta-3d`；PATH 里已有 `C:\Users\Xiaoyu\AppData\Roaming\npm`，`sculta`/`sculta-mcp` 命令可直接用）。`sculta --version` → 0.4.6。Cargo 也在，可编译 native 版，但 WASM 已够用（CLI 全功能一致）。
- 包源码缓存了一份在 `.openloop/tmp/sculta/sculta-3d-0.4.6/`（SKILL.md、docs/reference/cli.md、docs/reference/language-and-formats.md、README 等）。

### 2.2 接入 OpenLoop 的两条通道
1. **全局技能 `sculta`**（ManageSkill 装的）：`C:\Users\Xiaoyu\AppData\Roaming\OpenLoop\skills\sculta\`，含 SKILL.md；下一轮各工作区会话自动启用（发现即启用）。技能文件来自官方包（GPL-3.0）。
2. **全局 MCP 服务端 `sculta`**：`C:\Users\Xiaoyu\AppData\Roaming\OpenLoop\mcp\sculta\mcp.json`：
   ```json
   { "id": "sculta", "name": "Sculta 3D 建模引擎",
     "command": "cmd.exe", "args": ["/c", "sculta-mcp"], "timeoutMs": 60000 }
   ```
   stdio 传输，已用真实 JSON-RPC 探测过：tools/list 返回 `eval / inspect / tx / export` 四个工具（与官方一致）。本工作区账本激活集已登记 `mcp.sculta` 且 **active:true**（另有并发会话曾启用过，当前生效）。
   - 为什么 command 用 `cmd.exe /c sculta-mcp` 而不是直接 `sculta-mcp`：OpenLoop 的 MCP 客户端 `McpClient` 用 `ProcessStartInfo` 直接 CreateProcess，不解析 PATH、只补 .exe 扩展名，认不出 npm 的 `.cmd` 垫片；`ExecutableResolver`（Shell 工具用的）知道绕，但 McpClient 没接它——这就是「McpClient 启动 npm 垫片命令会报找不到」的坑。`cmd.exe /c` 是绕开它的标准做法（与 `ExecutableResolver` 同一策略）。已验证可跑。

## 3. 怎么用（研究出的工作流）

### 3.1 从零建模 → .glb
用 MCP eval 工具（或 CLI `sculta eval`）写 Sculta-Pipe：
- 语法：`名 = 图元 | 操作 | 操作`，多行 `|` 可续；标量/宏/列表推导；`units("mm")` 声明单位（.glb 自动缩放成米）。
- 图元：`box/cyl(r,h,segs)/cone/sphere/torus/pipe/gear/extrude2d/revolve/loft/thread/arc_tube/tube/text3d/load(.glb|.obj|.stl)`；`at=/z0=/rot=` 摆放。
- 操作：`add/cut/intersect`（批量 `at=[...]`）、`bevel(vertical|top_rim|…, w)`、`shell(t, open_top=true)`、`subsurf`、`extrude/inset`（面选择器）、`mirror/array/radial/decimate`、`move/rot/scale`、`on(base)/align/align_z0`。
- 材质：`mat("名", color=(r,g,b), metallic=, roughness=, alpha=, transmission=, ior=, emissive=, emissive_strength=)`，sRGB 自动转线性进 .glb。
- 查询：`section(part, z)`（截面环/面积）、`clearance(a,b)`（最小间距）、`del("名")` 清理。
- 严格校验：默认 `strict`，WT=ok NM=0 才算过；`--critique`/`lint` 做工艺检查与装配接触图（INTERSECTING/CONTACT/NEAR_GAP/DISJOINT）。
- 导出：`eval(out: ["x.glb"], scene: true)`（scene=true 才带全部命名部件与材质；单部件可省略）。
- 实测量例（本次跑的齿轮副）：`pinion`（12 齿钢）+ `wheel`（24 齿黄铜、6 孔）→ `gears.glb`（91,844 B，2 节点多材质）+ 512 iso 预览，106 ms 完成，`section` 查询 2 环。样例文件在 `docs/tcf-sculta/`。

### 3.2 雕塑已有 .glb → TCF 面板
- 打开：`TargetOpen(kind=file, path="<工作区内的 .glb>")`（用户也可 `/tcf 模型.glb`）。首开渲染器 dump 全量节点骨架到覆盖层 sidecar：`<工作区>/.openloop/tcf/<模型名>.sidecar.json`。
- 覆盖层 JSON schema（viewer.js 实测）：顶层 `version / asset / background / camera{position,target} / nodes[] / materials[]`；每节点 `path（'0/2/1' 斜杠索引）或 name / position / rotation（四元数）/ scale / visible`；每材质 `name / color('#rrggbb') / opacity / wireframe`。
- 编辑：`TargetReplace`/`TargetAppend` 改覆盖层 → **持久态**（改动立刻写盘、实时叠加到预览，无保存按钮）。改节点位置/缩放/可见性、材质颜色/透明度，预览即变。
- 相机与背景也在覆盖层（改 camera.position/target 与 background 调取景）。
- 演示路径：`docs/tcf-sculta/gears.glb` 已在工作区，可直接 `TargetOpen(kind=file, path="docs/tcf-sculta/gears.glb")` 看面板效果（隐藏/移动 wheel 验证叠加）。

## 4. 注意事项 / 遗留

- 覆盖层只动变换与材质，**不烘焙回 .glb**：要改几何（加孔、改轮廓）回到 sculta 改脚本重导出（GLTFExporter 是上游明确不做项）。
- 运行中的 A/I 进程从 `D:\PUB\OpenLoop\backends` 启动（i.json 显示 0.1.121），**它们的工具集是启动时装载的**；mcp.sculta 清单是刚写入的，进程**不会热加载**——A/I 下一次重启/换版后，新会话才稳定拿到 eval/inspect/tx/export 四个工具（本会话已拿到，是因为并发会话正好在清单写好后开了新轮、装上了）。技能下一轮自动启用。要走迭代换版才看得见的部分：无（纯配置变更，重启进程即生效；壳不用换）。
- 想「直接对话建模」：对 A/I 说「用 sculta 画一个带螺纹的 M6 螺栓，导出到工作区」即可——工具已就位。
- 中文路径/参数（若有）走 zcurl 的 --body-file/--body-env，不直接进 argv。
