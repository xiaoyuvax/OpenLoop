namespace OpenLoop.App
{
    /// <summary>
    /// 浏览器锁定的「用户输入」一侧：在页面里装一层输入吞噬器。
    /// 由 <c>AddScriptToExecuteOnDocumentCreatedAsync</c> 常驻注入，每个新文档（含 iframe）解析前就执行，
    /// 不依赖导航完成后补注入；锁定时另加 pointer-events:none 阻断鼠标/滚轮/触摸。
    /// 页面里的拦截不影响 Agent：ExecuteScriptAsync 走 CoreWebView2 API，不经过页面事件。
    /// </summary>
    internal static class BrowserInputLock
    {
        private const string Body =
            "if(!window.__openloopLock){window.__openloopLock={locked:false};" +
            // isTrusted=false 是页面/Agent 用脚本合成的点击：不能拦，否则 EvalBrowserScript 的 element.click() 也会失效
            "var stop=function(e){var l=window.__openloopLock;if(!l||!l.locked||e.isTrusted===false)return;" +
            "e.preventDefault();e.stopPropagation();e.stopImmediatePropagation();};" +
            "var types=['mousedown','mouseup','click','dblclick','auxclick','contextmenu','wheel'," +
            "'pointerdown','pointerup','touchstart','touchend','touchmove','dragstart','dragover','drop'," +
            "'keydown','keyup','keypress','selectstart'];" +
            "for(var i=0;i<types.length;i++)window.addEventListener(types[i],stop,{capture:true,passive:false});}" +
            "window.__openloopLock.locked=!!locked;" +
            "var id='__openloop_lock_style';" +
            // 常驻脚本在文档解析前执行，此时 documentElement 可能还没建：样式等 DOM 就绪再挂
            "var sync=function(){var s=document.getElementById(id);" +
            "if(locked){if(!s){s=document.createElement('style');s.id=id;" +
            "s.textContent='html,body{pointer-events:none!important;user-select:none!important}';" +
            "document.documentElement.appendChild(s);}}" +
            "else if(s&&s.parentNode){s.parentNode.removeChild(s);}" +
            "try{if(document.activeElement&&document.activeElement.blur)document.activeElement.blur();}catch(x){}};" +
            "if(document.documentElement)sync();else document.addEventListener('DOMContentLoaded',sync);" +
            "return locked?'locked':'unlocked';";

        public static string Script(bool locked) => "(function(locked){" + Body + "})(" + (locked ? "true" : "false") + ")";
    }
}
