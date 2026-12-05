namespace OpenLoop.I
{
    /// <summary>
    /// TCF 预览资产（<c>src/TCF/runtime</c>：viewer.html / viewer.js / viewer.css 等）的内容指纹。
    ///
    /// 与 openui / Web 壳一样，这套资产不是版本节点。指纹从壳迁到 I：跨平台没有 WinForms 壳，
    /// 迭代末尾由 I 侧把 <c>src/TCF/runtime</c> 同步进 <c>%APPDATA%\OpenLoop\tcf\runtime</c>，
    /// 指纹跟着 I 升版。放 I 才不会让没壳的平台丢更新。
    ///
    /// 漏改改不了：<c>OpenLoop.I.csproj</c> 的 <c>VerifyTcfAssetsGate</c> 目标核对。
    /// </summary>
    internal static class TcfAssets
    {
        public const string Hash = "640fc7c6ddbdafe67a89266585fe5c64b254fa1a618d09151b1727069dae1b6d";
    }
}
