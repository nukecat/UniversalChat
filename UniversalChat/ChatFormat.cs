using System.Text.RegularExpressions;
using UnityEngine;

namespace UniversalChat
{
    /// <summary>Helpers for Unity rich text (&lt;b&gt;, &lt;i&gt;, &lt;color&gt;, &lt;size&gt;).</summary>
    public static class ChatFormat
    {
        // Minecraft-like palette, handy for adapters
        public const string White    = "#FFFFFF";
        public const string Gray     = "#AAAAAA";
        public const string DarkGray = "#555555";
        public const string Red      = "#FF5555";
        public const string Gold     = "#FFAA00";
        public const string Yellow   = "#FFFF55";
        public const string Green    = "#55FF55";
        public const string Aqua     = "#55FFFF";
        public const string Blue     = "#5555FF";
        public const string Pink     = "#FF55FF";

        // Any <tag ...>: Unity's own tags plus everything TextMeshPro adds (<sprite>, <mark>, <font>, <space>, <voffset>, <#rrggbb> ...).
        static readonly Regex AnyTag   = new Regex(@"</?[A-Za-z#!][^<>]*>");
        static readonly Regex ColorTag = new Regex(@"</?color(=[^>]*)?>", RegexOptions.IgnoreCase);

        public static string Colorize(string text, string hex) { return "<color=" + hex + ">" + text + "</color>"; }
        public static string Colorize(string text, Color c)    { return Colorize(text, "#" + ColorUtility.ToHtmlStringRGB(c)); }
        public static string Bold(string text)                 { return "<b>" + text + "</b>"; }
        public static string Italic(string text)               { return "<i>" + text + "</i>"; }
        public static string Size(string text, int size)       { return "<size=" + size + ">" + text + "</size>"; }

        /// <summary>Removes all rich text tags (Unity's and TextMeshPro's). Repeats until nothing is left to remove,
        /// so "&lt;&lt;b&gt;b&gt;" cannot rebuild a tag from the pieces.</summary>
        public static string Strip(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string prev;
            do { prev = text; text = AnyTag.Replace(text, ""); } while (text != prev);
            return text;
        }

        /// <summary>Removes only color tags (used for the drop shadow).</summary>
        public static string StripColors(string text) { return string.IsNullOrEmpty(text) ? text : ColorTag.Replace(text, ""); }

        static readonly Regex SpriteTag  = new Regex(@"<sprite\b[^>]*>", RegexOptions.IgnoreCase);
        static readonly Regex SpriteAttr = new Regex(@"\s+(color|tint)=[^\s>]+", RegexOptions.IgnoreCase);

        /// <summary>Removes TextMeshPro &lt;sprite&gt; tags (only the TextMeshPro engine can draw them).</summary>
        public static string StripSprites(string text) { return string.IsNullOrEmpty(text) ? text : SpriteTag.Replace(text, ""); }

        /// <summary>Text for the drop-shadow copy: colours removed, sprites kept but fully transparent so the
        /// shadow still lines up with the real text without drawing a second icon.</summary>
        public static string ForShadow(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = StripColors(text);
            return SpriteTag.Replace(text, m =>
            {
                string tag = SpriteAttr.Replace(m.Value, "");
                return tag.Substring(0, tag.Length - 1) + " color=#00000000>";
            });
        }
    }
}
