using System.Text;
using System.Text.Json;

namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// 表格快速渲染：宿主直接截取 markdown 表格，生成一段自包含注入脚本放进 WebView 渲染。
    /// 不写盘、不建应用目录、不走模型。样式 = openui 模板（references/runtime/openui.css 的
    /// :root 变量与 .table/.table-wrap 组件，此处内联为常量），视觉与 LoopApp 页面一致。
    /// </summary>
    public static class LoopAppTableRender
    {
        /// <summary>openui 模板的表格与页面样式（从 openui.css 提炼：设计令牌 + body + 表格组件）。</summary>
        private const string TemplateCss = @":root{--ui-bg:#f5f6f9;--ui-bg-soft:#eef0f4;--ui-surface:#ffffff;--ui-surface-2:#f3f5f8;--ui-line:#e7eaf1;--ui-line-soft:#eef1f6;--ui-text:#1c2333;--ui-muted:#5c6577;--ui-faint:#98a0b3;--ui-accent:#3b6ef5;--ui-accent-soft:rgba(59,110,245,.08);--ui-ok:#178a56;--ui-warn:#b26a00;--ui-err:#d5455c;--ui-radius:10px;--ui-radius-sm:6px;--ui-shadow:0 1px 2px rgba(16,24,40,.06),0 2px 6px rgba(16,24,40,.05);--ui-font:'Segoe UI Variable Text','Segoe UI',system-ui,-apple-system,'Microsoft YaHei UI',sans-serif}
@media(prefers-color-scheme:dark){:root{--ui-bg:#0f1115;--ui-bg-soft:#161920;--ui-surface:#1c2029;--ui-surface-2:#232836;--ui-line:#2c3242;--ui-line-soft:#222836;--ui-text:#e6e9ef;--ui-muted:#99a1b3;--ui-faint:#6b7383;--ui-accent:#5b8cff;--ui-accent-soft:#1e2a4a;--ui-shadow:0 1px 2px rgba(0,0,0,.4),0 2px 6px rgba(0,0,0,.28)}}
*{box-sizing:border-box}
html,body{height:100%}
body{margin:0;background:var(--ui-bg);color:var(--ui-text);font:13px/1.55 var(--ui-font);padding:16px}
.table{width:100%;border-collapse:collapse;font-size:13px}
.table th,.table td{padding:7px 10px;text-align:left;border-bottom:1px solid var(--ui-line-soft);white-space:normal}
.table th{font-size:11px;font-weight:600;color:var(--ui-faint);background:var(--ui-surface);border-bottom:1px solid var(--ui-line);position:sticky;top:0;z-index:1;text-transform:uppercase;letter-spacing:.4px;white-space:nowrap}
.table tbody tr:nth-child(even){background:color-mix(in srgb,var(--ui-bg-soft) 45%,transparent)}
.table tbody tr:hover{background:var(--ui-accent-soft)}
.table-wrap{border:1px solid var(--ui-line);border-radius:var(--ui-radius);overflow:auto;box-shadow:var(--ui-shadow)}";

        /// <summary>生成注入脚本：解析 markdown 表格 → 按 openui 模板渲染成 table.table 放进 table-wrap。</summary>
        public static string Script(string markdown)
        {
            string md = JsonSerializer.Serialize(markdown ?? "");
            string css = JsonSerializer.Serialize(TemplateCss);
            var sb = new StringBuilder();
            sb.AppendLine("(function(){");
            sb.AppendLine("var md = " + md + ";");
            sb.AppendLine("var css = " + css + ";");
            sb.AppendLine("var style=document.createElement('style');style.textContent=css;document.head.appendChild(style);");
            sb.AppendLine("var lines=md.split('\\n');var header=[],rows=[],gotHeader=false,inFence=false;");
            sb.AppendLine("for(var i=0;i<lines.length;i++){");
            sb.AppendLine("  var line=lines[i].trim();");
            sb.AppendLine("  if(/^```/.test(line)){inFence=!inFence;continue;}");
            sb.AppendLine("  if(inFence||line.indexOf('|')<0||line.indexOf('    ')==0)continue;");
            sb.AppendLine("  var rest=line.replace(/\\|/g,'').replace(/[:\\s]/g,'');");
            sb.AppendLine("  if(/^-+$/.test(rest))continue;");
            sb.AppendLine("  var cells=line.replace(/^\\|/,'').replace(/\\|$/,'').split('|').map(function(s){return s.trim();});");
            sb.AppendLine("  if(!gotHeader){header=cells;gotHeader=true;}else{rows.push(cells);}");
            sb.AppendLine("}");
            sb.AppendLine("function esc(s){return String(s==null?'':s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/\"/g,'&quot;');}");
            sb.AppendLine("var th=header.map(function(c){return '<th>'+esc(c)+'</th>';}).join('');");
            sb.AppendLine("var tr=rows.map(function(r){return '<tr>'+r.map(function(c){return '<td>'+esc(c)+'</td>';}).join('')+'</tr>';}).join('');");
            sb.AppendLine("document.body.innerHTML='<div class=\"table-wrap\"><table class=\"table\"><thead><tr>'+th+'</tr></thead><tbody>'+tr+'</tbody></table></div>';");
            // 量表格自身而不是 documentElement.scrollHeight：模板里 html,body{height:100%}，
            // 页高恒等于视口高度，独立窗口会按侧栏高度开窗而不是按表格
            sb.AppendLine("var tbl=document.querySelector('table.table');var old=tbl.style.width;tbl.style.width='max-content';");
            sb.AppendLine("var pad=34;var tw=Math.ceil(tbl.scrollWidth)+pad;var theight=Math.ceil(tbl.getBoundingClientRect().height)+pad;tbl.style.width=old;");
            sb.AppendLine("var over=document.documentElement.scrollWidth-window.innerWidth;");
            sb.AppendLine("return JSON.stringify({header:header.length,rows:rows.length,width:tw,height:theight,viewport:window.innerWidth,overflowX:over});");
            sb.AppendLine("})();");
            return sb.ToString();
        }
    }
}