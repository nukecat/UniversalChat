using UnityEngine;
using UnityEngine.UI;
#if TMP
using System.Runtime.CompilerServices;
#if IL2CPP
using Il2CppTMPro;     // MelonLoader's generated interop assembly prefixes the namespace
#else
using TMPro;
#endif
#endif

namespace UniversalChat
{
    enum UiAlign { UpperLeft, MiddleLeft }

    /// <summary>The few things the uGUI renderer needs from a text component, so it does not care
    /// whether it is legacy UI Text or TextMeshPro.</summary>
    interface IUiText
    {
        RectTransform Rect { get; }
        float PreferredWidth { get; }

        /// <summary>Width the given text would take with this component's font and size (no wrapping).</summary>
        float MeasureWidth(string text);
        void SetText(string text);
        void SetFontSize(int size);
        void SetColor(Color color);

        /// <summary>Applies the adapter's font choices; each engine uses the one that is meant for it.</summary>
        void ApplyFonts(Font legacy, object tmpFont, object tmpSprites);
    }

    sealed class LegacyUiText : IUiText
    {
        readonly Text t;
        readonly Font defaultFont;

        public LegacyUiText(GameObject go, Font font, UiAlign align, bool rich, bool wrap)
        {
            defaultFont = font;
            t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = 16;
            t.color = Color.white;
            t.alignment = align == UiAlign.MiddleLeft ? TextAnchor.MiddleLeft : TextAnchor.UpperLeft;
            t.supportRichText = rich;
            t.horizontalOverflow = wrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.text = "";
        }

        public RectTransform Rect { get { return t.rectTransform; } }
        public float PreferredWidth { get { return t.preferredWidth; } }

        public float MeasureWidth(string text)
        {
            // same computation Text.preferredWidth does, for an arbitrary string
            return t.cachedTextGeneratorForLayout.GetPreferredWidth(text, t.GetGenerationSettings(Vector2.zero)) / t.pixelsPerUnit;
        }

        public void SetText(string text) { t.text = text; }
        public void SetFontSize(int size) { t.fontSize = size; }
        public void SetColor(Color color) { t.color = color; }
        public void ApplyFonts(Font legacy, object tmpFont, object tmpSprites) { t.font = legacy != null ? legacy : defaultFont; }
    }

#if TMP
    /// <summary>TextMeshPro backend. Only compiled when a TextMeshPro DLL is found for the current target (define TMP).
    /// Every entry point is NoInlining so a game without TMP fails inside a try/catch in the caller,
    /// not while the caller itself is being compiled.</summary>
    sealed class TmpUiText : IUiText
    {
        readonly TextMeshProUGUI t;
        readonly TMP_FontAsset defaultFont;

        TmpUiText(GameObject go, UiAlign align, bool rich, bool wrap)
        {
            t = go.AddComponent<TextMeshProUGUI>();
            defaultFont = t.font;
            t.richText = rich;
            t.raycastTarget = false;
            t.color = Color.white;
            t.alignment = align == UiAlign.MiddleLeft ? TextAlignmentOptions.Left : TextAlignmentOptions.TopLeft;
            t.overflowMode = TextOverflowModes.Overflow;
#pragma warning disable CS0618
            t.enableWordWrapping = wrap;   // newer TMP calls it textWrappingMode, the old name still works
#pragma warning restore CS0618
            t.text = "";
        }

        /// <summary>True if the game ships TMP with a default font asset (TMP Essential Resources).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsAvailable()
        {
            return TMP_Settings.defaultFontAsset != null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static IUiText Create(GameObject go, UiAlign align, bool rich, bool wrap)
        {
            return new TmpUiText(go, align, rich, wrap);
        }

        public RectTransform Rect { get { return t.rectTransform; } }
        public float PreferredWidth { get { return t.preferredWidth; } }
        public float MeasureWidth(string text) { return t.GetPreferredValues(text).x; }
        public void SetText(string text) { t.text = text; }
        public void SetFontSize(int size) { t.fontSize = size; }
        public void SetColor(Color color) { t.color = color; }

        public void ApplyFonts(Font legacy, object tmpFont, object tmpSprites)
        {
            TMP_FontAsset fa = tmpFont as TMP_FontAsset;
            if (fa != null) t.font = fa;
            else if (defaultFont != null) t.font = defaultFont;

            t.spriteAsset = tmpSprites as TMP_SpriteAsset;   // null = TextMeshPro's default sprite asset
        }
    }
#endif
}
