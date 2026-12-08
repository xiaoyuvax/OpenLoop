using System.Text.RegularExpressions;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// 会话全文检索的匹配器：literal 子串（不区分大小写）或 <c>re:</c> 前缀的 .NET 正则。
    /// ReadSession 的 query、会话总览页与表格视图的搜索框共用这一份判据，别各写一套。
    /// 正则超时按 0 命中处理（模型可能给出 catastrophic backtracking 的模式，不能把整轮卡死）。
    /// </summary>
    public sealed class SessionMatcher
    {
        private const string RegexPrefix = "re:";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

        private readonly Regex _regex;

        private SessionMatcher(string query, Regex regex)
        {
            Query = query;
            _regex = regex;
        }

        /// <summary>去掉首尾空白后的检索词（原样，含 re: 前缀）。</summary>
        public string Query { get; }

        /// <summary>正则模式下解析失败的原因；literal 模式恒为 null。</summary>
        public string Error { get; private init; }

        public bool IsRegex => _regex != null;

        /// <summary>空检索词返回 null：调用方按「没有检索」处理。</summary>
        public static SessionMatcher Create(string query)
        {
            query = query?.Trim();
            if (string.IsNullOrEmpty(query)) return null;
            if (!query.StartsWith(RegexPrefix, StringComparison.Ordinal))
                return new SessionMatcher(query, null);

            string pattern = query[RegexPrefix.Length..];
            try
            {
                return new SessionMatcher(query,
                    new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout));
            }
            catch (ArgumentException ex)
            {
                return new SessionMatcher(query, null) { Error = ex.Message };
            }
        }

        /// <summary>某段文本里的全部命中（起点 + 长度），按出现顺序。</summary>
        public List<(int Index, int Length)> Finds(string text)
        {
            var list = new List<(int, int)>();
            if (string.IsNullOrEmpty(text) || Error != null) return list;
            if (_regex == null)
            {
                int index = 0;
                while ((index = text.IndexOf(Query, index, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    list.Add((index, Query.Length));
                    index += Query.Length;
                }
                return list;
            }

            try
            {
                foreach (Match match in _regex.Matches(text))
                {
                    if (match.Length <= 0) continue;
                    list.Add((match.Index, match.Length));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                list.Clear();
            }
            return list;
        }

        /// <summary>一段文本里的命中处数（与 <see cref="Finds"/> 同口径）。</summary>
        public int Count(string text) => Finds(text).Count;

        /// <summary>是否命中这段文本（不比处数，能提前退出）。</summary>
        public bool Any(string text) => Finds(text).Count > 0;
    }
}
