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

        static readonly Regex AnyTag   = new Regex(@"</?(b|i|size|color|material|quad)(=[^>]*)?>", RegexOptions.IgnoreCase);
        static readonly Regex ColorTag = new Regex(@"</?color(=[^>]*)?>", RegexOptions.IgnoreCase);

        public static string Colorize(string text, string hex) { return "<color=" + hex + ">" + text + "</color>"; }
        public static string Colorize(string text, Color c)    { return Colorize(text, "#" + ColorUtility.ToHtmlStringRGB(c)); }
        public static string Bold(string text)                 { return "<b>" + text + "</b>"; }
        public static string Italic(string text)               { return "<i>" + text + "</i>"; }
        public static string Size(string text, int size)       { return "<size=" + size + ">" + text + "</size>"; }

        /// <summary>Removes all rich text tags.</summary>
        public static string Strip(string text)       { return string.IsNullOrEmpty(text) ? text : AnyTag.Replace(text, ""); }

        /// <summary>Removes only color tags (used for the drop shadow).</summary>
        public static string StripColors(string text) { return string.IsNullOrEmpty(text) ? text : ColorTag.Replace(text, ""); }
    }
}
