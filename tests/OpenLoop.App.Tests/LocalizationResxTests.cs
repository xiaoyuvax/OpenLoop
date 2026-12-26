using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 资源一致性：中性（中文）与英文卫星资源必须同 key 集；英文值不得残留中文
    /// （语言菜单的「中文」条目除外）。F-44bcd3f1：英文界面下缺 key 会回落成中文 key。
    /// </summary>
    public class LocalizationResxTests
    {
        private static readonly ResourceManager Rm =
            new("OpenLoop.App.Resources.Strings", typeof(Localization).Assembly);

        private static Dictionary<string, string> Load(string culture)
        {
            ResourceSet set = string.IsNullOrEmpty(culture)
                ? Rm.GetResourceSet(CultureInfo.InvariantCulture, true, true)
                : Rm.GetResourceSet(CultureInfo.GetCultureInfo(culture), true, true);
            Assert.NotNull(set);
            var map = new Dictionary<string, string>();
            foreach (DictionaryEntry entry in set)
                map[(string)entry.Key] = entry.Value as string ?? "";
            return map;
        }

        [Fact]
        public void Neutral_and_english_have_the_same_keys()
        {
            var zh = Load("");
            var en = Load("en");

            var onlyZh = zh.Keys.Except(en.Keys).OrderBy(k => k).ToList();
            var onlyEn = en.Keys.Except(zh.Keys).OrderBy(k => k).ToList();

            Assert.True(onlyZh.Count == 0, "missing in Strings.en.resx: " + string.Join(" | ", onlyZh));
            Assert.True(onlyEn.Count == 0, "missing in Strings.resx: " + string.Join(" | ", onlyEn));
        }

        [Fact]
        public void English_values_do_not_contain_chinese()
        {
            var en = Load("en");
            var cjk = new Regex(@"[\u4e00-\u9fff]");
            var bad = en.Where(p => p.Key != "MenuLanguageZh" && cjk.IsMatch(p.Value))
                        .Select(p => p.Key + " = " + p.Value)
                        .OrderBy(s => s)
                        .ToList();

            Assert.True(bad.Count == 0, "Chinese left in Strings.en.resx: " + string.Join(" | ", bad));
        }
    }
}
