namespace OpenLoop.I
{
    /// <summary>
    /// openui 技能资产（<c>src/OpenUI/skills/openui</c>：LoopApp 的 css / js / 图标 / SKILL.md / 手册）的内容指纹。
    ///
    /// 为什么放在 I 而不是壳：openui 是可迭代资产、不是版本节点（没有 &lt;Version&gt;），改它不会让任何二进制升版。
    /// 指纹记在 I 的源码里，改 openui 必须同步改这里的 <see cref="Hash"/>，I 的内容指纹随之变化 → I patch 升版 →
    /// 迭代末尾把 <c>src/OpenUI/skills/openui</c> 同步进 <c>%APPDATA%\OpenLoop\skills\openui</c>（<c>IterationRunner</c>）。
    /// 放 I 而不是壳，是因为 Web 壳跨平台部署没有 WinForms 壳；I 每个平台都在，跟着 I 迭代才能把新资产发出去。
    ///
    /// 漏改改不了：<c>OpenLoop.I.csproj</c> 的 <c>VerifyOpenUiAssetsGate</c> 目标用同一套算法核对，
    /// 不一致直接编译失败，并在错误里给出算出来的新值（复制过来替换 <see cref="Hash"/> 即可）。
    /// 那处内联任务与本文件是同一算法的镜像：改这里的算法必须同步改它，否则两边算出的值不同（构建会报错）。
    /// </summary>
    internal static class OpenUiAssets
    {
        /// <summary>
        /// <c>src/OpenUI/skills/openui</c> 整个目录的指纹，见 <see cref="AssetFingerprints.Compute"/>。
        /// 改了该目录里任何文件（含新增/删除）都要重算并替换这个值。
        /// </summary>
        public const string Hash = "6f9337ca3fc367158f08406df326b6a70a281dd0af8c4ecbcba8cd88aeffad26";
    }
}
