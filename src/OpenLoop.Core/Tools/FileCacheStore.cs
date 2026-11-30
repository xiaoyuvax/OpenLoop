using System;
using System.Collections.Generic;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// ReadFile 解码/骨架的内存缓存（进程级 LRU，不落盘）。
    /// key = 工作区 + 绝对路径 + mtime + size：文件被改过就自动不命中。
    /// 只读工具用：命中免重复读盘解码；进程重启后重算一次，可接受（骨架/哈希缓存纯内存的设计决策）。
    /// 收编的完整输出另走 ToolOutputStore 落盘，不在这。
    /// </summary>
    public static class FileCacheStore
    {
        private sealed class Entry
        {
            public string[] Lines;
            public bool IsUtf8;
            public string EncodingName;
            public DateTime LastUsed;
            public long Bytes;
        }

        /// <summary>内存上限（约 64MB 行文本）；超出按最近使用时间逐出最旧的。</summary>
        private const long MaxBytes = 64L * 1024 * 1024;

        private static readonly Dictionary<string, Entry> _map = new(StringComparer.Ordinal);
        private static long _totalBytes;
        private static readonly object _gate = new();

        /// <summary>缓存键：工作区根 + 绝对路径 + 最后写入时间 + 长度。文件变过（mtime/size）即换键。</summary>
        public static string Key(string workspaceRoot, string full, long length, DateTime mtime)
            => (workspaceRoot ?? "") + "\u0001" + full + "\u0001" + mtime.ToBinary() + "\u0001" + length;

        public static bool TryGet(string key, out string[] lines, out bool isUtf8, out string encodingName)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var entry))
                {
                    entry.LastUsed = DateTime.UtcNow;
                    lines = entry.Lines;
                    isUtf8 = entry.IsUtf8;
                    encodingName = entry.EncodingName;
                    return true;
                }
            }
            lines = null;
            isUtf8 = false;
            encodingName = null;
            return false;
        }

        public static void Put(string key, string[] lines, bool isUtf8, string encodingName, long approxBytes)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var old)) _totalBytes -= old.Bytes;
                _map[key] = new Entry
                {
                    Lines = lines,
                    IsUtf8 = isUtf8,
                    EncodingName = encodingName,
                    LastUsed = DateTime.UtcNow,
                    Bytes = Math.Max(approxBytes, 1)
                };
                _totalBytes += _map[key].Bytes;
                Evict();
            }
        }

        /// <summary>写工具（WriteFile/EditFile）成功后调用：该路径缓存作废。</summary>
        public static void Invalidate(string key)
        {
            lock (_gate)
            {
                if (_map.Remove(key, out var entry)) _totalBytes -= entry.Bytes;
            }
        }

        private static void Evict()
        {
            while (_totalBytes > MaxBytes && _map.Count > 1)
            {
                string victim = null;
                DateTime oldest = DateTime.MaxValue;
                foreach (var pair in _map)
                {
                    if (pair.Value.LastUsed < oldest)
                    {
                        oldest = pair.Value.LastUsed;
                        victim = pair.Key;
                    }
                }
                if (victim == null) break;
                _totalBytes -= _map[victim].Bytes;
                _map.Remove(victim);
            }
        }
    }
}