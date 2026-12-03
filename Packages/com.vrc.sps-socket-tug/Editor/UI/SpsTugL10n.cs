using System;
using UnityEditor;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>支持语言：简体中文 / 日本語 / English / 한국어。</summary>
    internal enum SpsTugLanguage
    {
        Zh = 0,
        Ja = 1,
        En = 2,
        Ko = 3
    }

    /// <summary>
    /// 四语言（中 / 日 / 英 / 韩）轻量本地化中心。
    /// 持久化在 EditorPrefs 中；首次启动自动匹配系统语言。
    /// </summary>
    internal static class SpsTugL10n
    {
        private const string PrefKey = "SpsTug_EditorLanguage";

        private static bool _loaded;
        private static SpsTugLanguage _current = SpsTugLanguage.Zh;

        internal static event Action LanguageChanged;

        internal static SpsTugLanguage Current
        {
            get
            {
                if (!_loaded)
                {
                    _loaded = true;
                    if (EditorPrefs.HasKey(PrefKey))
                    {
                        var v = EditorPrefs.GetInt(PrefKey, 0);
                        _current = (v >= 0 && v <= 3) ? (SpsTugLanguage)v : SpsTugLanguage.Zh;
                    }
                    else
                    {
                        _current = DetectDefaultLanguage();
                    }
                }
                return _current;
            }
            set
            {
                _loaded = true;
                if (_current == value) return;
                _current = value;
                EditorPrefs.SetInt(PrefKey, (int)value);
                LanguageChanged?.Invoke();
            }
        }

        private static SpsTugLanguage DetectDefaultLanguage()
        {
            switch (Application.systemLanguage)
            {
                case SystemLanguage.Japanese:
                    return SpsTugLanguage.Ja;
                case SystemLanguage.Korean:
                    return SpsTugLanguage.Ko;
                case SystemLanguage.Chinese:
                case SystemLanguage.ChineseSimplified:
                case SystemLanguage.ChineseTraditional:
                    return SpsTugLanguage.Zh;
                default:
                    return SpsTugLanguage.En;
            }
        }

        /// <summary>内联四语选择器（中 / 日 / 英 / 韩），零字典查找开销且编译期安全。</summary>
        internal static string T(string zh, string ja, string en, string ko)
        {
            switch (Current)
            {
                case SpsTugLanguage.Ja: return ja;
                case SpsTugLanguage.En: return en;
                case SpsTugLanguage.Ko: return ko;
                default: return zh;
            }
        }

        /// <summary>按当前语言格式化时间（秒）。</summary>
        internal static string FormatSeconds(float sec)
        {
            switch (Current)
            {
                case SpsTugLanguage.Ja: return $"{sec:F2} 秒";
                case SpsTugLanguage.En: return $"{sec:F2} s";
                case SpsTugLanguage.Ko: return $"{sec:F2} 초";
                default: return $"{sec:F2} 秒";
            }
        }

        /// <summary>按当前语言返回带符号的毫米显示。</summary>
        internal static string FormatSignedMm(float meters)
        {
            return $"{meters * 1000f:+0.0;-0.0;0.0} mm";
        }
    }
}
