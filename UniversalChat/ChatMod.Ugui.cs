using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace UniversalChat
{
    /// <summary>
    /// uGUI renderer. Keys/typing still come from IMGUI *events* (ChatMod.HandleEvent); this part only draws,
    /// with a Canvas + legacy UI Text, no IMGUI drawing calls and no TextMeshPro dependency.
    /// If anything here throws, the mod logs it once and falls back to the IMGUI renderer.
    /// </summary>
    public partial class ChatMod
    {
        const int MaxRows = 24;
        const int MaxSugRows = 8;

        class RowUi
        {
            public GameObject Go;
            public Image Bg;
            public CanvasGroup Group;
            public IUiText Text;
            public Line Source;
        }

        class SugRowUi
        {
            public GameObject Go;
            public RectTransform Rect;
            public Image Hi;
            public IUiText Text;
        }

        bool uguiTried, uguiReady, uVisible = true;
        bool uTmp;                    // true = TextMeshPro, false = legacy UI Text
        static bool tmpActive;        // read by Safe()
        Font uFont;                   // legacy Text only
        GameObject uRoot;
        RectTransform uCanvasRect, uPanel, uLinesRect, uInputRect, uInputTextRect, uSugBoxRect, uSelRect, uCaretRect;
        IUiText uInputText;
        Image uInputBg, uSugBg, uSelImg, uCaretImg;
        int uShownCaret = -1, uShownAnchor = -1;

        readonly List<RowUi> uRows = new List<RowUi>();
        readonly List<SugRowUi> uSugRows = new List<SugRowUi>();
        readonly List<IUiText> uTexts = new List<IUiText>();
        readonly List<Line> uVis = new List<Line>();
        readonly List<float> uAlpha = new List<float>();

        float uScale = -1f, uChatW = -1f, uInputW = -1f, uBlockW, uInputH, uOpacity = -1f;
        float uOffX = -1f, uOffY = -1f, uSugBoxW, uSugPrefixW;
        bool uRight, uShadowOn, uShadowWarned;
        int uFs = -1, uFontRev = -1, sugRev, uSugRevShown = -1;
        string uLastDisplay;

        // ------------------------------------------------------------ small helpers

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name);
            var rt = go.AddComponent<RectTransform>();   // replaces the plain Transform
            rt.SetParent(parent, false);
            return rt;
        }

        static void BottomLeft(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
        }

        static void Stretch(RectTransform rt, float left, float bottom, float right, float top)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        static Font LoadFont()
        {
            Font f = null;
            try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }       // Unity 2022.2+ / 6
            if (f == null) try { f = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { } // older Unity
            if (f == null) try { f = Font.CreateDynamicFontFromOSFont("Arial", 16); } catch { }
            return f;
        }

        IUiText NewText(string name, Transform parent, UiAlign align, bool rich, bool wrap)
        {
            RectTransform rt = NewRect(name, parent);
            IUiText t;
#if TMP
            if (uTmp) t = TmpUiText.Create(rt.gameObject, align, rich, wrap);
            else t = new LegacyUiText(rt.gameObject, uFont, align, rich, wrap);
#else
            t = new LegacyUiText(rt.gameObject, uFont, align, rich, wrap);
#endif
            uTexts.Add(t);
            return t;
        }

        /// <summary>Decides once whether TextMeshPro can be used (compiled in, present in the game, has a font).</summary>
        bool TryEnableTmp()
        {
#if TMP
            if (string.Equals(cfgTextEngine.Value, "LEGACY", System.StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                if (TmpUiText.IsAvailable()) return true;
                LoggerInstance.Msg("TextMeshPro has no default font asset in this game, using legacy Text.");
            }
            catch (System.Exception ex)
            {
                LoggerInstance.Msg("TextMeshPro not usable (" + ex.GetType().Name + "), using legacy Text.");
            }
#endif
            return false;
        }

        // ------------------------------------------------------------ build

        bool EnsureUgui()
        {
            if (uguiReady) return true;
            if (uguiTried) return false;
            uguiTried = true;

            uTmp = TryEnableTmp();
            tmpActive = uTmp;
            if (!uTmp)
            {
                uFont = LoadFont();
                if (uFont == null) throw new System.Exception("no built-in font found");
            }
            LoggerInstance.Msg("uGUI text engine: " + (uTmp ? "TextMeshPro" : "legacy Text"));

            uRoot = new GameObject("UniversalChat_UI");
            UnityEngine.Object.DontDestroyOnLoad(uRoot);

            Canvas canvas = uRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;                       // above (almost) everything
            canvas.pixelPerfect = true;                        // snap rects to whole pixels: no 1px gaps / dark seams between line backgrounds

            CanvasScaler scaler = uRoot.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;                    // scale with screen height (like the IMGUI version)
            // no GraphicRaycaster on purpose: the chat never blocks clicks meant for the game

            uCanvasRect = uRoot.GetComponent<RectTransform>();

            // The panel is a block as wide as the widest of messages / input, glued to the bottom-left or
            // bottom-right corner (anchors, pivot, size and offsets are set in ApplyUguiMetrics).
            // Everything inside is bottom-left anchored and placed with AlignX.
            uPanel = NewRect("Panel", uRoot.transform);
            BottomLeft(uPanel);

            // chat lines: a bottom-anchored stack that grows upward
            uLinesRect = NewRect("Lines", uPanel);
            BottomLeft(uLinesRect);
            VerticalLayoutGroup vlg = uLinesRect.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.childAlignment = TextAnchor.LowerLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.spacing = 0f;
            ContentSizeFitter fit = uLinesRect.gameObject.AddComponent<ContentSizeFitter>();
            fit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            for (int i = 0; i < MaxRows; i++) uRows.Add(NewLineRow());

            // input bar
            uInputRect = NewRect("Input", uPanel);
            BottomLeft(uInputRect);
            uInputBg = uInputRect.gameObject.AddComponent<Image>();
            uInputBg.raycastTarget = false;
            uInputRect.gameObject.AddComponent<RectMask2D>();

            // selection highlight sits BEHIND the text (sibling order = draw order), the caret in front of it
            uSelRect = NewRect("Selection", uInputRect);
            BottomLeft(uSelRect);
            uSelImg = uSelRect.gameObject.AddComponent<Image>();
            uSelImg.raycastTarget = false;
            uSelImg.color = SelectionColor;
            uSelImg.enabled = false;

            uInputText = NewText("InputText", uInputRect, UiAlign.MiddleLeft, false, false);
            uInputTextRect = uInputText.Rect;
            BottomLeft(uInputTextRect);

            uCaretRect = NewRect("Caret", uInputRect);
            BottomLeft(uCaretRect);
            uCaretImg = uCaretRect.gameObject.AddComponent<Image>();
            uCaretImg.raycastTarget = false;
            uCaretImg.color = Color.white;
            uInputRect.gameObject.SetActive(false);

            // suggestion box
            uSugBoxRect = NewRect("Suggestions", uPanel);
            BottomLeft(uSugBoxRect);
            uSugBg = uSugBoxRect.gameObject.AddComponent<Image>();
            uSugBg.raycastTarget = false;
            for (int i = 0; i < MaxSugRows; i++)
            {
                RectTransform rr = NewRect("Sug", uSugBoxRect);
                BottomLeft(rr);
                var so = new SugRowUi { Go = rr.gameObject, Rect = rr };
                so.Hi = rr.gameObject.AddComponent<Image>();
                so.Hi.raycastTarget = false;
                so.Hi.color = new Color(1f, 1f, 1f, 0f);
                so.Text = NewText("Text", rr, UiAlign.MiddleLeft, true, false);
                Stretch(so.Text.Rect, SugPad, 0f, SugPad, 0f);
                rr.gameObject.SetActive(false);
                uSugRows.Add(so);
            }
            uSugBoxRect.gameObject.SetActive(false);

            uguiReady = true;
            return true;
        }

        RowUi NewLineRow()
        {
            RectTransform rt = NewRect("Line", uLinesRect);
            GameObject go = rt.gameObject;
            var row = new RowUi { Go = go };

            row.Bg = go.AddComponent<Image>();
            row.Bg.raycastTarget = false;
            row.Group = go.AddComponent<CanvasGroup>();
            row.Group.interactable = false;
            row.Group.blocksRaycasts = false;

            // the row's own layout group makes its height follow the (wrapped) text
            VerticalLayoutGroup lg = go.AddComponent<VerticalLayoutGroup>();
            lg.padding = new RectOffset(4, 4, 1, 1);
            lg.childControlWidth = true;
            lg.childControlHeight = true;
            lg.childForceExpandWidth = true;
            lg.childForceExpandHeight = false;

            row.Text = NewText("Text", rt, UiAlign.UpperLeft, true, true);
            // the drop shadow is applied by ApplyUguiShadows (TextShadow setting)

            go.SetActive(false);
            return row;
        }

        void FallBackToImgui(System.Exception ex)
        {
            useUgui = false;
            tmpActive = false;
            LoggerInstance.Error("uGUI renderer failed, falling back to IMGUI" + (ex != null ? ": " + ex : "."));
            if (uRoot != null) uRoot.SetActive(false);
        }

        // ------------------------------------------------------------ per frame

        void UpdateUgui()
        {
            if (!useUgui) return;
            try
            {
                if (!EnsureUgui()) { FallBackToImgui(null); return; }

                bool visible = ChatAPI.Enabled;
                if (uVisible != visible) { uVisible = visible; uRoot.SetActive(visible); }
                if (!visible) return;

                float s = Mathf.Max(0.5f, cfgScale.Value);
                int fs = Mathf.Clamp(cfgFontSize.Value, 8, 64);
                float canvasW = uCanvasRect.rect.width / s;
                float chatW = ChatWidthFor(canvasW);
                float inputW = InputWidthFor(canvasW);
                bool right = SideRight;
                float offX = GapX;
                float offY = GapY;
                if (ShadowOn != uShadowOn || s != uScale || fs != uFs || Mathf.Abs(chatW - uChatW) > 0.5f || Mathf.Abs(inputW - uInputW) > 0.5f ||
                    cfgOpacity.Value != uOpacity || right != uRight || offX != uOffX || offY != uOffY)
                    ApplyUguiMetrics(s, fs, chatW, inputW, right, offX, offY);
                if (uFontRev != ChatAPI.FontRevision) ApplyUguiFonts();

                UpdateUguiLines();
                UpdateUguiInput();
                UpdateUguiSuggestions();
            }
            catch (System.Exception ex) { FallBackToImgui(ex); }
        }

        /// <summary>Pushes the adapter's font choices (ChatAPI.Font / TmpFont / TmpSpriteAsset) to every text.</summary>
        void ApplyUguiFonts()
        {
            uFontRev = ChatAPI.FontRevision;
            foreach (IUiText t in uTexts) t.ApplyFonts(ChatAPI.Font, ChatAPI.TmpFont, ChatAPI.TmpSpriteAsset);
            ApplyUguiShadows();   // a new font means a new material: the shadow has to be set up again
            uLastDisplay = null;
            uSugRevShown = -1;
        }

        void ApplyUguiMetrics(float s, int fs, float chatW, float inputW, bool right, float offX, float offY)
        {
            uScale = s; uFs = fs; uChatW = chatW; uInputW = inputW; uOpacity = cfgOpacity.Value;
            uRight = right; uOffX = offX; uOffY = offY;
            uBlockW = Mathf.Max(chatW, inputW);
            uInputH = fs + 10f;

            // panel: corner-anchored, scaled around that corner so it never drifts off-screen
            Vector2 corner = new Vector2(right ? 1f : 0f, 0f);
            uPanel.anchorMin = corner;
            uPanel.anchorMax = corner;
            uPanel.pivot = corner;
            uPanel.localScale = new Vector3(s, s, 1f);
            uPanel.sizeDelta = new Vector2(uBlockW, 0f);
            uPanel.anchoredPosition = new Vector2((right ? -offX : offX) * s, offY * s);

            // messages and input are both flush with the chosen side, each with its own width
            uLinesRect.sizeDelta = new Vector2(chatW, 0f);
            uLinesRect.anchoredPosition = new Vector2(AlignX(uBlockW, chatW), uInputH + 4f);

            uInputRect.sizeDelta = new Vector2(inputW, uInputH);
            uInputRect.anchoredPosition = new Vector2(AlignX(uBlockW, inputW), 0f);
            uInputTextRect.sizeDelta = new Vector2(4000f, uInputH);
            uInputBg.color = new Color(0f, 0f, 0f, Mathf.Clamp01(uOpacity + 0.1f));

            // the suggestion box is positioned every frame in UpdateUguiSuggestions
            uSugBg.color = new Color(0f, 0f, 0f, Mathf.Clamp01(uOpacity + 0.2f));

            foreach (IUiText t in uTexts) t.SetFontSize(fs);
            ApplyUguiShadows();
            foreach (RowUi r in uRows) r.Bg.color = new Color(0f, 0f, 0f, uOpacity);

            uLastDisplay = null;
            uSugRevShown = -1;
        }

        /// <summary>Drop shadow on the message lines (not on the input or the suggestion box).</summary>
        void ApplyUguiShadows()
        {
            bool on = ShadowOn;
            bool ok = true;
            Color c = new Color(0.2f, 0.2f, 0.2f, 1f);
            foreach (RowUi row in uRows) ok &= row.Text.SetShadow(on, c, 1f);
            uShadowOn = on;

            if (on && !ok && !uShadowWarned)
            {
                uShadowWarned = true;
                LoggerInstance.Msg("Text shadow: this TextMeshPro font's shader has no Underlay, so lines are drawn without a shadow.");
            }
        }

        void UpdateUguiLines()
        {
            bool open = ChatAPI.IsOpen;
            int maxLines = Mathf.Clamp(open ? cfgOpenLines.Value : cfgClosedLines.Value, 1, MaxRows);
            scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, lines.Count - maxLines));

            float now = Time.unscaledTime;
            uVis.Clear();
            uAlpha.Clear();
            for (int i = lines.Count - 1 - scroll; i >= 0 && uVis.Count < maxLines; i--)
            {
                Line l = lines[i];
                float a = open ? 1f : Fade(now - l.Time);
                if (a <= 0f) break;                // older lines are even more faded
                uVis.Add(l);
                uAlpha.Add(a);
            }

            int count = uVis.Count;
            for (int r = 0; r < uRows.Count; r++)
            {
                RowUi row = uRows[r];
                if (r >= count)
                {
                    if (row.Go.activeSelf) row.Go.SetActive(false);
                    continue;
                }

                int vi = count - 1 - r;            // row 0 = oldest visible line
                if (!row.Go.activeSelf) row.Go.SetActive(true);
                if (row.Source != uVis[vi])
                {
                    row.Source = uVis[vi];
                    row.Text.SetText(Shown(uVis[vi]));
                }
                row.Group.alpha = uAlpha[vi];
            }
        }

        void UpdateUguiInput()
        {
            bool open = ChatAPI.IsOpen;
            if (uInputRect.gameObject.activeSelf != open) uInputRect.gameObject.SetActive(open);
            if (!open) return;

            ClampEdit();

            // text, selection, caret position and scrolling only change when the text, the caret or the metrics do
            if (uLastDisplay != input || uShownCaret != caret || uShownAnchor != anchor)
            {
                if (uLastDisplay != input) uInputText.SetText(input);
                uLastDisplay = input;
                uShownCaret = caret;
                uShownAnchor = anchor;

                UpdateInputScroll(uInputW - 8f);
                float baseX = 4f - inputScroll;
                uInputTextRect.anchoredPosition = new Vector2(baseX, 0f);

                if (HasSel)
                {
                    float a = PrefixWidthUi(SelStart), b = PrefixWidthUi(SelEnd);
                    uSelRect.anchoredPosition = new Vector2(baseX + a, 3f);
                    uSelRect.sizeDelta = new Vector2(b - a, uInputH - 6f);
                }
                uSelImg.enabled = HasSel;

                float cx = baseX + PrefixWidthUi(caret);
                if (caret >= input.Length && !HasSel)   // Minecraft-style underscore at the end
                {
                    uCaretRect.anchoredPosition = new Vector2(cx + 1f, 4f);
                    uCaretRect.sizeDelta = new Vector2(uFs * 0.6f, 2f);
                }
                else                                    // thin bar when editing in the middle / with a selection
                {
                    uCaretRect.anchoredPosition = new Vector2(cx, 3f);
                    uCaretRect.sizeDelta = new Vector2(1.5f, uInputH - 6f);
                }
            }

            uCaretImg.enabled = ((int)((Time.unscaledTime - blinkEpoch) * 2f)) % 2 == 0;
        }

        /// <summary>Width of input[0..count) as it is drawn in the input bar.
        /// The trailing "|" keeps trailing spaces from being ignored by the text generators.</summary>
        float PrefixWidthUi(int count)
        {
            count = Mathf.Clamp(count, 0, input.Length);
            if (count == 0) return 0f;
            return uInputText.MeasureWidth(input.Substring(0, count) + "|") - uInputText.MeasureWidth("|");
        }

        void UpdateUguiSuggestions()
        {
            bool show = ChatAPI.IsOpen && sugs.Count > 0;
            if (uSugBoxRect.gameObject.activeSelf != show) uSugBoxRect.gameObject.SetActive(show);
            if (!show) { uSugRevShown = -1; return; }

            if (uSugRevShown != sugRev)
            {
                uSugRevShown = sugRev;

                int total = sugs.Count;
                int rows = Mathf.Min(total, MaxSugRows);
                int start = suggestIndex < rows ? 0 : suggestIndex - rows + 1;   // keep the selection visible
                float rowH = uFs + 4f;
                float widest = 0f;

                for (int r = 0; r < uSugRows.Count; r++)
                {
                    SugRowUi ro = uSugRows[r];
                    if (r >= rows)
                    {
                        if (ro.Go.activeSelf) ro.Go.SetActive(false);
                        continue;
                    }

                    int idx = start + r;
                    Sug sg = sugs[idx];
                    bool selected = sg.Selectable && idx == suggestIndex;

                    if (!ro.Go.activeSelf) ro.Go.SetActive(true);
                    ro.Text.SetText(RowMarkup(sg, selected));
                    ro.Hi.color = new Color(1f, 1f, 1f, selected ? 0.22f : 0f);   // highlight bar behind the choice
                    ro.Rect.anchoredPosition = new Vector2(0f, (rows - 1 - r) * rowH);
                    widest = Mathf.Max(widest, ro.Text.PreferredWidth);
                }

                uSugBoxW = Mathf.Min(uBlockW, Mathf.Max(160f, widest + SugPad * 2f + 20f));
                uSugBoxRect.sizeDelta = new Vector2(uSugBoxW, rows * rowH);
                for (int r = 0; r < rows; r++) uSugRows[r].Rect.sizeDelta = new Vector2(uSugBoxW, rowH);

                uSugPrefixW = PrefixWidthUi(sugStart);
            }

            // Line the box up with the word being completed (or the offending word). Done every frame because
            // the input text scrolls; kept inside the block so it never leaves the screen.
            float wordX = AlignX(uBlockW, uInputW) + 4f - inputScroll + uSugPrefixW;
            float boxX = Mathf.Clamp(wordX - SugPad, 0f, Mathf.Max(0f, uBlockW - uSugBoxW));
            uSugBoxRect.anchoredPosition = new Vector2(boxX, uInputH + 2f);
        }
    }
}
