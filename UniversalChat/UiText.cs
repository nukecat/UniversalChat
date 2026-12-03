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

        /// <summary>Drop shadow down-right of the text by `distance` chat pixels. Returns false if this text
        /// cannot draw one (e.g. a TextMeshPro font whose shader has no Underlay); then it simply has none.</summary>
        bool SetShadow(bool enabled, Color color, float distance);

        /// <summary>Applies the adapter's font choices; each engine uses the one that is meant for it.</summary>
        void ApplyFonts(Font legacy, object tmpFont, object tmpSprites);
    }

    sealed class LegacyUiText : IUiText
    {
        readonly Text t;
        readonly Font defaultFont;
        Shadow shadow;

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

        public bool SetShadow(bool enabled, Color color, float distance)
        {
            if (shadow == null)
            {
                if (!enabled) return true;
                shadow = t.gameObject.AddComponent<Shadow>();   // UI mesh effect: ignores rich-text colours
            }
            shadow.effectColor = color;
            shadow.effectDistance = new Vector2(distance, -distance);
            shadow.enabled = enabled;
            return true;
        }
    }

#if TMP
    /// <summary>TextMeshPro backend. Only compiled when a TextMeshPro DLL is found for the current target (define TMP).
    /// Every entry point is NoInlining so a game without TMP fails inside a try/catch in the caller,
    /// not while the caller itself is being compiled.</summary>
    sealed class TmpUiText : IUiText
    {
        readonly TextMeshProUGUI t;
        readonly TMP_FontAsset defaultFont;
        bool shadowApplied;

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

        /// <summary>
        /// Shadow through the SDF shader's Underlay: part of the same mesh as the text, so it can never drift out of
        /// line (wrapping, size tags, sprites, font swaps) the way a second text object does. Works on this text's
        /// own material instance, never on the game's shared one. Call again after the font or font size changes.
        /// </summary>
        public bool SetShadow(bool enabled, Color color, float distance)
        {
            try
            {
                if (!enabled)
                {
                    if (shadowApplied)   // only touch the material if we changed it
                    {
                        Material off = t.fontMaterial;
                        if (off != null) off.DisableKeyword("UNDERLAY_ON");
                        t.UpdateMeshPadding();
                        shadowApplied = false;
                    }
                    return true;
                }

                Material m = t.fontMaterial;   // per-text instance
                if (m == null || !m.HasProperty("_UnderlayColor")) { shadowApplied = false; return false; }

                // Underlay offsets are in font-atlas units, not pixels: convert "distance chat pixels" using
                // (atlas texels -> screen) = gradientScale * ratioC * fontSize / samplingPointSize.
                float gradient = m.HasProperty("_GradientScale") ? m.GetFloat("_GradientScale") : 6f;
                float ratioC = m.HasProperty("_ScaleRatioC") ? Mathf.Max(0.1f, m.GetFloat("_ScaleRatioC")) : 1f;
                float point = 0f;
#pragma warning disable CS0618
                try { if (t.font != null) point = t.font.fontInfo.PointSize; } catch { }
#pragma warning restore CS0618
                if (point <= 1f) point = 90f;   // typical sampling size if the asset does not say

                float perUnit = Mathf.Max(0.01f, gradient * ratioC * t.fontSize / point);
                float offset = Mathf.Clamp(distance / perUnit, 0.05f, 1f);

                m.EnableKeyword("UNDERLAY_ON");
                m.SetColor("_UnderlayColor", color);
                m.SetFloat("_UnderlayOffsetX", offset);
                m.SetFloat("_UnderlayOffsetY", -offset);
                m.SetFloat("_UnderlayDilate", 0f);
                m.SetFloat("_UnderlaySoftness", 0f);
                t.UpdateMeshPadding();   // the quad needs room for the shadow
                t.SetVerticesDirty();
                shadowApplied = true;
                return true;
            }
            catch
            {
                shadowApplied = false;
                return false;
            }
        }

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
