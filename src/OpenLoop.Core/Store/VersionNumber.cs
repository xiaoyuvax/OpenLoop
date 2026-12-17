using System.Text.Json;
using System.Text.Json.Serialization;
using OpenLoop.Core.Serialization;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// Harness 激活版本的版本号：v&lt;major&gt;.&lt;minor&gt;（docs/DESIGN-HARNESS-EVOLUTION.md §4.1）。
    /// 旧的整数版本按 major.0 兼容读取；直改升 major，演进/采纳在线上递增 minor。
    /// </summary>
    [JsonConverter(typeof(VersionNumberJson))]
    public readonly record struct VersionNumber(int Major, int Minor) : IComparable<VersionNumber>
    {
        public static readonly VersionNumber None = new(0, 0);

        /// <summary>数值比较（v2.10 &gt; v2.9）；同时也是排序键。</summary>
        public int CompareTo(VersionNumber other)
            => Major != other.Major ? Major.CompareTo(other.Major) : Minor.CompareTo(other.Minor);

        /// <summary>同线递增（minor + n）；major 由调用方决定（直改新开一线）。</summary>
        public VersionNumber WithMinor(int minor) => new(Major, minor);
        public VersionNumber NextMinor() => new(Major, Minor + 1);
        public VersionNumber NextMajor() => new(Major + 1, 0);

        public static VersionNumber Parse(string text)
            => TryParse(text, out var version) ? version : throw new FormatException("无法解析版本号：" + text);

        public static bool TryParse(string text, out VersionNumber version)
        {
            version = None;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
            if (s.Length == 0) return false;
            int dot = s.IndexOf('.');
            if (dot < 0)
                return int.TryParse(s, out int n) && n >= 0 && (version = new VersionNumber(n, 0)) == version;
            if (!int.TryParse(s[..dot], out int major) || major < 0) return false;
            if (!int.TryParse(s[(dot + 1)..], out int minor) || minor < 0) return false;
            version = new VersionNumber(major, minor);
            return true;
        }

        public static implicit operator VersionNumber(int legacy) => new(legacy, 0);

        public static VersionNumber operator +(VersionNumber value, int minor) => new(value.Major, value.Minor + minor);
        public static bool operator >(VersionNumber left, VersionNumber right) => left.CompareTo(right) > 0;
        public static bool operator <(VersionNumber left, VersionNumber right) => left.CompareTo(right) < 0;
        public static bool operator >=(VersionNumber left, VersionNumber right) => left.CompareTo(right) >= 0;
        public static bool operator <=(VersionNumber left, VersionNumber right) => left.CompareTo(right) <= 0;

        /// <summary>文件名 / 存储用的数字形式：<c>1.4</c>（展示统一写 <c>v{Version}</c>）。</summary>
        public override string ToString() => $"{Major}.{Minor}";

        /// <summary>界面展示形式：<c>v1.4</c>。</summary>
        public string Display => $"v{Major}.{Minor}";
    }

    /// <summary>版本号在 JSON 里写字符串 <c>"1.4"</c>，读时兼容旧整数（按 <c>N.0</c>）。</summary>
    public sealed class VersionNumberJson : JsonConverter<VersionNumber>, IAotJsonConverter
    {
        internal static readonly VersionNumberJson Instance = new();

        public override VersionNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int legacy))
                return new VersionNumber(legacy, 0);
            if (reader.TokenType == JsonTokenType.String)
            {
                string text = reader.GetString();
                if (VersionNumber.TryParse(text, out var version)) return version;
            }
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                using var doc = JsonDocument.ParseValue(ref reader);
                if (TryReadObject(doc.RootElement, out var version)) return version;
                throw new JsonException("无法解析版本号：StartObject");
            }
            throw new JsonException("无法解析版本号：" + reader.TokenType);
        }

        private static bool TryReadObject(JsonElement element, out VersionNumber version)
        {
            version = VersionNumber.None;
            if (element.ValueKind != JsonValueKind.Object) return false;
            int? major = null;
            int? minor = null;
            foreach (JsonProperty prop in element.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out int number)) continue;
                if (string.Equals(prop.Name, "major", StringComparison.OrdinalIgnoreCase)) major = number;
                else if (string.Equals(prop.Name, "minor", StringComparison.OrdinalIgnoreCase)) minor = number;
            }
            if (major == null || minor == null) return false;
            version = new VersionNumber(major.Value, minor.Value);
            return true;
        }

        public override void Write(Utf8JsonWriter writer, VersionNumber value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());

        object IAotJsonConverter.ReadAot(JsonElement element, JsonSerializerOptions options)
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int legacy))
                return new VersionNumber(legacy, 0);
            if (element.ValueKind == JsonValueKind.String && VersionNumber.TryParse(element.GetString(), out var version))
                return version;
            if (element.ValueKind == JsonValueKind.Object && TryReadObject(element, out var objVersion))
                return objVersion;
            throw new JsonException("无法解析版本号：" + element.ValueKind);
        }

        void IAotJsonConverter.WriteAot(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => writer.WriteStringValue(((VersionNumber)value).ToString());
    }
}
