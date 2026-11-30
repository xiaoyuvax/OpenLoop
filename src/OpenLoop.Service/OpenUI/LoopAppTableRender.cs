using System.Text;
using System.Text.Json;

namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// 快速表格渲染：把 markdown 表格原文生成一段自包含 JS，注入浏览器直接展示，
    /// 不写盘、不建应用目录。样式内联（接近 openui 的 table/card 观感），脚本一次注入即出结果。
    /// </summary>
    public static class LoopAppTableRender
    {
        /// <summary>生成注入脚本：清空 body 后渲染 markdown 表格。markdown 经 JSON 转义，安全嵌入。</summary>
        public static string Script(string markdown)
        {
            string md = JsonSerializer.Serialize(markdown ?? "");
            var sb = new StringBuilder();
            sb.AppendLine("(function(){");
            sb.AppendLine("var md = " + md + ";");
            sb.AppendLine("var css = "
                + "\"body{font-family:system-ui,-apple-system,'Segoe UI','Microsoft YaHei',sans-serif;"
                + "background:#f5f6f8;margin:0;padding:16px;color:#1b2633;}"
                + ".table-wrap{border:1px solid #d9dde3;border-radius:10px;overflow:auto;"
                + "box-shadow:0 1px 3px rgba(0,0,0,.08);background:#fff;}"
                + "table{width:100%;border-collapse:collapse;font-size:13px;}"
                + "th,td{padding:8px 12px;text-align:left;border-bottom:1px solid #eceff3;}"
                + "th{font-size:11px;font-weight:600;color:#7a8696;background:#fafbfc;position:sticky;top:0;"
                + "text-transform:uppercase;letter-spacing:.03em;}"
                + "tbody tr:nth-child(even){background:#f8fafb;}"
                + "tbody tr:hover{background:#eef4fb;}"
                + "h1{font-size:16px;margin:0 0 12px;}\";");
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
            sb.AppendLine("document.body.innerHTML='<h1>表格</h1><div class=\"table-wrap\"><table><thead><tr>'+th+'</tr></thead><tbody>'+tr+'</tbody></table></div>';");
            sb.AppendLine("return JSON.stringify({header:header.length,rows:rows.length});");
            sb.AppendLine("})();");
            return sb.ToString();
        }
    }
}