using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace UniversalChat
{
    /// <summary>
    /// uGUI renderer. Keys/typing still come from IMGUI *events* (ChatMod.HandleKeys); this part only draws,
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
            public IUiText ShadowText;   // TextMeshPro only: dark copy behind the text (TMP ignores UI Shadow)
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
        RectTransform uCanvasRect, uPanel, uLinesRect, uInputRect, uInputTextRect, uSugBoxRect;
        IUiText uInputText;
        Image uInputBg, uSugBg;

        readonly List<RowUi> uRows = new List<RowUi>();
        readonly List<SugRowUi> uSugRows = new List<SugRowUi>();
        readonly List<IUiText> uTexts = new List<IUiText>();
        readonly List<Line> uVis = new List<Line>();
        readonly List<float> uAlpha = new List<float>();

        float uScale = -1f, uW = -1f, uOpacity = -1f;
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

            CanvasScaler scaler = uRoot.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;                    // scale with screen height (like the IMGUI version)
            // no GraphicRaycaster on purpose: the chat never blocks clicks meant for the game

            uCanvasRect = uRoot.GetComponent<RectTransform>();

            uPanel = NewRect("Panel", uRoot.transform);
            BottomLeft(uPanel);
            uPanel.anchoredPosition = new Vector2(8f, 8f);
            uPanel.sizeDelta = Vector2.zero;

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
            uInputText = NewText("InputText", uInputRect, UiAlign.MiddleLeft, false, false);
            uInputTextRect = uInputText.Rect;
            BottomLeft(uInputTextRect);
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
                Stretch(so.Text.Rect, 6f, 0f, 6f, 0f);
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
            if (uTmp)
            {
                // TextMeshPro ignores UI mesh effects, so draw a dark copy one pixel down-right behind the text.
                // It ignores the layout group and mirrors the row padding (4,1) shifted by (+1,-1).
                row.ShadowText = NewText("Shadow", rt, UiAlign.UpperLeft, true, true);
                row.ShadowText.SetColor(new Color(0.2f, 0.2f, 0.2f, 1f));
                row.ShadowText.Rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                Stretch(row.ShadowText.Rect, 5f, 0f, 3f, 2f);
                row.ShadowText.Rect.SetAsFirstSibling();
            }
            else
            {
                Shadow sh = row.Text.Rect.gameObject.AddComponent<Shadow>();   // drop shadow, ignores rich-text colours
                sh.effectColor = new Color(0.2f, 0.2f, 0.2f, 1f);
                sh.effectDistance = new Vector2(1f, -1f);
            }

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
                float chatW = Mathf.Clamp(uCanvasRect.rect.width / s * cfgWidth.Value, 320f, 960f);
                if (s != uScale || fs != uFs || Mathf.Abs(chatW - uW) > 0.5f || cfgOpacity.Value != uOpacity)
                    ApplyUguiMetrics(s, fs, chatW);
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
            uLastDisplay = null;
            uSugRevShown = -1;
        }

        void ApplyUguiMetrics(float s, int fs, float chatW)
        {
            uScale = s; uFs = fs; uW = chatW; uOpacity = cfgOpacity.Value;
            float inputH = fs + 10f;

            uPanel.localScale = new Vector3(s, s, 1f);

            uLinesRect.sizeDelta = new Vector2(chatW, 0f);
            uLinesRect.anchoredPosition = new Vector2(0f, inputH + 4f);

            uInputRect.sizeDelta = new Vector2(chatW, inputH);
            uInputRect.anchoredPosition = Vector2.zero;
            uInputTextRect.sizeDelta = new Vector2(4000f, inputH);
            uInputBg.color = new Color(0f, 0f, 0f, Mathf.Clamp01(uOpacity + 0.1f));

            uSugBoxRect.anchoredPosition = new Vector2(0f, inputH + 2f);
            uSugBg.color = new Color(0f, 0f, 0f, Mathf.Clamp01(uOpacity + 0.2f));

            foreach (IUiText t in uTexts) t.SetFontSize(fs);
            foreach (RowUi r in uRows) r.Bg.color = new Color(0f, 0f, 0f, uOpacity);

            uLastDisplay = null;
            uSugRevShown = -1;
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
                    row.Text.SetText(uVis[vi].Text);
                    if (row.ShadowText != null) row.ShadowText.SetText(uVis[vi].Shadow);
                }
                row.Group.alpha = uAlpha[vi];
            }
        }

        void UpdateUguiInput()
        {
            bool open = ChatAPI.IsOpen;
            if (uInputRect.gameObject.activeSelf != open) uInputRect.gameObject.SetActive(open);
            if (!open) return;

            caret = Mathf.Clamp(caret, 0, input.Length);
            bool blink = ((int)(Time.unscaledTime * 2f)) % 2 == 0;
            // Minecraft-style blinking underscore at the end, solid bar when editing in the middle
            string display = caret >= input.Length ? input + (blink ? "_" : "") : input.Insert(caret, "|");

            if (display != uLastDisplay)
            {
                uLastDisplay = display;
                uInputText.SetText(display);
                float over = uInputText.PreferredWidth - (uW - 12f);       // scroll long lines
                uInputTextRect.anchoredPosition = new Vector2(4f - Mathf.Max(0f, over + 2f), 0f);
            }
        }

        void UpdateUguiSuggestions()
        {
            bool show = ChatAPI.IsOpen && sugs.Count > 0;
            if (uSugBoxRect.gameObject.activeSelf != show) uSugBoxRect.gameObject.SetActive(show);
            if (!show) { uSugRevShown = -1; return; }
            if (uSugRevShown == sugRev) return;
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

                string label = selected
                    ? ChatFormat.Bold(ChatFormat.Colorize(sg.Label, ChatFormat.Yellow))
                    : ChatFormat.Colorize(sg.Label, sg.Selectable ? "#DDDDDD" : "#8A8A8A");
                if (!string.IsNullOrEmpty(sg.Hint))
                    label += "   " + ChatFormat.Colorize(sg.Hint, selected ? "#AAAAAA" : "#7A7A7A");

                if (!ro.Go.activeSelf) ro.Go.SetActive(true);
                ro.Text.SetText(label);
                ro.Hi.color = new Color(1f, 1f, 1f, selected ? 0.22f : 0f);   // highlight bar behind the choice
                ro.Rect.anchoredPosition = new Vector2(0f, (rows - 1 - r) * rowH);
                widest = Mathf.Max(widest, ro.Text.PreferredWidth);
            }

            float boxW = Mathf.Min(uW, Mathf.Max(160f, widest + 32f));
            uSugBoxRect.sizeDelta = new Vector2(boxW, rows * rowH);
            for (int r = 0; r < rows; r++) uSugRows[r].Rect.sizeDelta = new Vector2(boxW, rowH);
        }
    }
}
