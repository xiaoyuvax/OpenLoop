using System.Text.Json;

namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// 独立窗口的关闭键：agent 传 <c>Ctrl+W</c> 这类写法，壳把它注入页面（页面自己不用写任何代码），
    /// 按下时经消息桥回调 <c>LoopAppKeyClose</c>，关窗并把页面一起销毁。
    ///
    /// 默认不设关闭键：Esc 这类键在表单里太容易误触，关窗的主要入口是窗口右上角的 X。
    /// 归一化、可用性校验与脚本生成都是纯函数，可单测。
    /// </summary>
    public static class LoopAppKey
    {
        /// <summary>把 <c>ctrl + w</c> 归一成 <c>ctrl+w</c>；空串/未知修饰键/只有修饰键/认不出的键名都返回空串（= 不设关闭键）。</summary>
        public static string Normalize(string spec)
        {
            string text = (spec ?? "").Trim();
            if (text.Length == 0) return "";

            string[] parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return "";

            string key = Alias(parts[^1].ToLowerInvariant());
            // 认不出的键名直接不设：否则提示说「按 xxx 关闭」却永远收不到
            if (!IsKey(key) || !Known(key)) return "";

            var mods = new List<string>();
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string mod = parts[i].ToLowerInvariant();
                if (mod is "ctrl" or "control") mod = "ctrl";
                else if (mod is "alt" or "option") mod = "alt";
                else if (mod is "shift") mod = "shift";
                else return "";
                if (!mods.Contains(mod)) mods.Add(mod);
            }

            IEnumerable<string> ordered = new[] { "ctrl", "alt", "shift" }.Where(mods.Contains);
            return string.Join("+", ordered.Append(key));
        }

        /// <summary>页面里注册 keydown 监听（捕获阶段，页面自己的处理抢不到）；归一化失败返回空串（什么都不注入）。</summary>
        public static string Script(string spec)
        {
            string normalized = Normalize(spec);
            if (normalized.Length == 0) return "";

            string[] parts = normalized.Split('+');
            string key = parts[^1];
            string ctrl = parts.Contains("ctrl") ? "true" : "false";
            string alt = parts.Contains("alt") ? "true" : "false";
            string shift = parts.Contains("shift") ? "true" : "false";

            // 换 key 时先摘旧监听，避免新旧两套同时生效
            return "(function(){" +
                   "var SPEC=" + JsonSerializer.Serialize(normalized) +
                   ",KEY=" + JsonSerializer.Serialize(key) + ";" +
                   "if(window.__openuiCloseKey===SPEC)return;" +
                   "if(window.__openuiCloseKeyHandler)" +
                   "window.removeEventListener('keydown',window.__openuiCloseKeyHandler,true);" +
                   "window.__openuiCloseKey=SPEC;" +
                   "window.__openuiCloseKeyHandler=function(e){" +
                   "if((e.key||'').toLowerCase()!==KEY)return;" +
                   "if(e.ctrlKey!==" + ctrl + "||e.altKey!==" + alt + "||e.shiftKey!==" + shift + ")return;" +
                   "e.preventDefault();e.stopPropagation();" +
                   "if(window.chrome&&chrome.webview)chrome.webview.postMessage({action:'LoopAppKeyClose'});" +
                   "};" +
                   "window.addEventListener('keydown',window.__openuiCloseKeyHandler,true);" +
                   "})()";
        }

        private static string Alias(string key) => key switch
        {
            "esc" => "escape",
            "space" => " ",
            "up" => "arrowup",
            "down" => "arrowdown",
            "left" => "arrowleft",
            "right" => "arrowright",
            "del" => "delete",
            "return" => "enter",
            _ => key
        };

        private static bool IsKey(string key)
        {
            if (key.Length == 0) return false;
            if (key is "ctrl" or "control" or "alt" or "shift" or "win") return false;
            return key == " " || key.All(char.IsLetterOrDigit);
        }

        /// <summary>浏览器认得的键名；不认识的（如 <c>hello</c>）不设关闭键。</summary>
        private static bool Known(string key)
        {
            switch (key)
            {
                case " ":
                case "escape":
                case "enter":
                case "tab":
                case "backspace":
                case "delete":
                case "insert":
                case "home":
                case "end":
                case "pageup":
                case "pagedown":
                case "arrowup":
                case "arrowdown":
                case "arrowleft":
                case "arrowright":
                    return true;
            }
            if (key.Length == 1 && char.IsLetterOrDigit(key[0])) return true;
            return key.Length is 2 or 3 && key[0] == 'f' && int.TryParse(key[1..], out int n) && n is >= 1 and <= 12;
        }
    }
}
