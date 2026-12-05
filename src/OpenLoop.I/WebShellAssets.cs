namespace OpenLoop.I
{
    /// <summary>
    /// Web 壳静态界面（<c>src/OpenLoop.Service/wwwroot</c>）的内容指纹。
    ///
    /// 为什么要它：Web 壳没有 <c>&lt;Version&gt;</c> 节点，改 app.js / css 不会让任何二进制升版，
    /// Web 壳又由 A/I 进程宿主（<c>WebUiHandler</c>）——跨平台没有 WinForms 壳可挂指纹门。
    /// 把它的指纹放进 I 源码：改 wwwroot 必须同步改 <see cref="Hash"/>，I 的内容指纹变化 → I patch 升版 →
    /// 迭代随 I 一起发布新的 wwwroot（A/I 各带一份）。这样 Web 壳跟 I 迭代，与 openui 资产同一套机制。
    ///
    /// 漏改改不了：<c>OpenLoop.I.csproj</c> 的 <c>VerifyWebShellAssetsGate</c> 目标核对，
    /// 算法与 <see cref="AssetFingerprints.Compute"/> 一致（与 csproj 内联任务镜像）。
    /// </summary>
    internal static class WebShellAssets
    {
        /// <summary>
        /// <c>src/OpenLoop.Service/wwwroot</c> 整个目录的指纹，见 <see cref="AssetFingerprints.Compute"/>。
        /// 改了该目录里任何文件（含新增/删除）都要重算并替换这个值。
        /// </summary>
        public const string Hash = "bbe0216ca4e21cfc2e36ff610318147edabaee6a51102885e613d470137cb6b5";
    }
}
