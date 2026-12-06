using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Brigadier.NET.Tree;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(UniversalChat.ChatMod), "UniversalChat", "1.1.0", "nukcat")]
// No [assembly: MelonGame] on purpose -> loads in any game.

namespace UniversalChat
{
    public partial class ChatMod : MelonMod
    {
        internal static ChatMod Instance;

        // Text = as printed, Plain = same without <sprite> tags (only TextMeshPro can draw those)
        class Line { public string Text; public string Plain; public string Shadow; public float Time; }

        const int MaxInput = 256;
        const int MaxSavedInputs = 50;

        readonly List<Line> lines = new List<Line>();
        readonly List<string> history = new List<string>();
        int historyIndex = -1;
        string draft;       // what was typed before Up started browsing the history
        string input = "";
        int scroll;
        int openFrame;
        bool swallowNext;   // the character event of the key press that opened the chat is still to come
        CursorLockMode savedLock;
        bool savedVisible;

        // input editing: caret + anchor = selection (anchor == caret means nothing is selected)
        int caret;
        int anchor;
        float inputScroll;      // how far the typed text is scrolled to the left, in chat pixels
        float blinkEpoch;       // caret blink restarts on every edit / move
        bool mouseSelecting;    // left button went down inside the input bar and is still held
        Rect imInput;           // IMGUI renderer: where the input bar was last drawn (chat units), for mouse hit tests

        // EventSystem navigation (arrows / submit on the game's own uGUI) is switched off while typing
        UnityEngine.EventSystems.EventSystem navSystem;
        bool navWasEnabled;

        // tab completion
        class Sug
        {
            public string Label;       // what is shown
            public string Hint;        // dim "what comes next" text
            public string Apply;       // full input after accepting
            public int Caret;          // caret position after accepting
            public bool Selectable;    // false = just a hint row (e.g. an argument placeholder)
            public bool Error;         // red syntax-error row (never shown together with suggestions)
            public int Start;          // index in the input where the completed / offending text starts
        }

        readonly List<Sug> sugs = new List<Sug>();   // selectable entries first, then hint rows
        int selectableCount;
        int suggestIndex = -1;
        int sugStart;          // index in `input` the suggestion box lines up with
        int collectStart;      // scratch: first start reported while collecting (-1 = none yet)
        string lastInput;
        int lastCaret = -1;

        // prefs
        MelonPreferences_Entry<string> cfgName;
        MelonPreferences_Entry<int> cfgFontSize;
        MelonPreferences_Entry<float> cfgScale;
        MelonPreferences_Entry<float> cfgWidth;
        MelonPreferences_Entry<float> cfgInputWidth;
        MelonPreferences_Entry<string> cfgSide;
        MelonPreferences_Entry<float> cfgOffsetX;
        MelonPreferences_Entry<float> cfgOffsetY;
        MelonPreferences_Entry<float> cfgPadding;
        MelonPreferences_Entry<bool> cfgErrors;
        MelonPreferences_Entry<string> cfgShadow;
        MelonPreferences_Entry<float> cfgOpacity;
        MelonPreferences_Entry<float> cfgFadeDelay;
        MelonPreferences_Entry<int> cfgClosedLines;
        MelonPreferences_Entry<int> cfgOpenLines;
        MelonPreferences_Entry<int> cfgMaxHistory;
        MelonPreferences_Entry<bool> cfgUnlockCursor;
        MelonPreferences_Entry<bool> cfgBlockInput;
        MelonPreferences_Entry<bool> cfgRichInput;
        MelonPreferences_Entry<bool> cfgDebug;
        MelonPreferences_Entry<string> cfgRenderer;
        MelonPreferences_Entry<string> cfgTextEngine;
        bool useUgui;

        GUIStyle lineStyle, shadowStyle, inputStyle, menuStyle;
        GUIContent measure;
        float guiScale = 1f;   // IMGUI: screen pixels per chat unit (GUI.matrix scale), for pixel snapping

        public override void OnInitializeMelon()
        {
            Instance = this;

            var cat = MelonPreferences.CreateCategory("UniversalChat");
            cfgName         = cat.CreateEntry("PlayerName", "Player");
            cfgFontSize     = cat.CreateEntry("FontSize", 16);
            cfgScale        = cat.CreateEntry("Scale", 1f);
            cfgWidth        = cat.CreateEntry("WidthPercent", 0.4f, description: "Width of the message list, as a fraction of the screen width.");
            cfgInputWidth   = cat.CreateEntry("InputWidthPercent", 0f, description: "Width of the input bar, as a fraction of the screen width. 0 = same as WidthPercent.");
            cfgSide         = cat.CreateEntry("Side", "LEFT", description: "LEFT or RIGHT: the screen edge the chat (messages, input and suggestions) sticks to.");
            cfgOffsetX      = cat.CreateEntry("OffsetX", 8f, description: "Gap between the chosen screen edge and the chat, in chat pixels.");
            cfgOffsetY      = cat.CreateEntry("OffsetY", 8f, description: "Gap between the bottom of the screen and the chat, in chat pixels.");
            cfgPadding      = cat.CreateEntry("Padding", 0f, description: "Extra space kept free on every screen border, in chat pixels. Added on top of OffsetX/OffsetY, and also keeps the chat off the opposite edge.");
            cfgShadow       = cat.CreateEntry("TextShadow", "AUTO", description: "AUTO = drop shadow on message lines where it can be drawn reliably (TextMeshPro: only if the font shader supports Underlay). OFF = never.");
            cfgErrors       = cat.CreateEntry("ShowSyntaxErrors", true, description: "Show red command errors (wrong argument type, unknown command, too many arguments) when there are no suggestions.");
            cfgOpacity      = cat.CreateEntry("BackgroundOpacity", 0.5f);
            cfgFadeDelay    = cat.CreateEntry("FadeDelaySeconds", 8f);
            cfgClosedLines  = cat.CreateEntry("VisibleLinesClosed", 10);
            cfgOpenLines    = cat.CreateEntry("VisibleLinesOpen", 20);
            cfgMaxHistory   = cat.CreateEntry("MaxHistory", 200);
            cfgUnlockCursor = cat.CreateEntry("UnlockCursorWhileOpen", true);
            cfgBlockInput   = cat.CreateEntry("BlockGameInput", true, description: "While the chat is open, hide keyboard and mouse input from the game (legacy UnityEngine.Input, IMGUI events, EventSystem navigation).");
            cfgRichInput    = cat.CreateEntry("AllowRichTextInput", false);
            cfgDebug        = cat.CreateEntry("DebugInput", false);
            cfgRenderer     = cat.CreateEntry("Renderer", "UGUI");   // "UGUI" or "IMGUI"
            cfgTextEngine   = cat.CreateEntry("TextEngine", "AUTO"); // uGUI only: "AUTO" (TextMeshPro if usable) or "LEGACY"

            ChatAPI.LocalName = cfgName.Value;
            ChatAPI.BlockGameInput = cfgBlockInput.Value;
            useUgui = string.Equals(cfgRenderer.Value, "UGUI", StringComparison.OrdinalIgnoreCase);

            InputBlocker.Install();
        }

        // ------------------------------------------------------------ state

        internal void SetOpen(bool open, string initialText)
        {
            if (ChatAPI.IsOpen == open) return;
            if (open && !ChatAPI.Enabled) return;
            if (open && !CanOpenNow()) return;

            ChatAPI.IsOpen = open;
            scroll = 0;
            ClearSuggestions();
            lastInput = null;
            mouseSelecting = false;

            if (open)
            {
                openFrame = Time.frameCount;
                input = (initialText ?? "").Replace("\r", "").Replace("\n", " ");
                if (input.Length > MaxInput) input = input.Substring(0, MaxInput);
                caret = anchor = input.Length;
                inputScroll = 0f;
                uLastDisplay = null;   // uGUI: redraw text / caret / scroll for the new session
                blinkEpoch = Time.unscaledTime;
                historyIndex = -1;
                draft = null;
                // Whoever opened the chat did it on a key press, and that same press still delivers a character
                // event (and for Enter / Escape a key event) to OnGUI this frame or the next. Dropped in HandleEvent.
                swallowNext = true;

                savedLock = Cursor.lockState;
                savedVisible = Cursor.visible;
                if (cfgUnlockCursor.Value) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            }
            else if (cfgUnlockCursor.Value)
            {
                Cursor.lockState = savedLock;
                Cursor.visible = savedVisible;
            }

            SetNavigationBlocked(open);
            ChatAPI.RaiseOpenState(open);
        }

        static bool CanOpenNow()
        {
            try { return ChatAPI.CanOpen == null || ChatAPI.CanOpen(); }
            catch (Exception ex) { MelonLogger.Error(ex); return false; }
        }

        /// <summary>Stops the game's uGUI EventSystem from moving the selection / pressing buttons with the keys typed here.</summary>
        void SetNavigationBlocked(bool block)
        {
            try
            {
                if (block)
                {
                    if (!ChatAPI.BlockGameInput) return;
                    var es = UnityEngine.EventSystems.EventSystem.current;
                    if (es == null) return;
                    navSystem = es;
                    navWasEnabled = es.sendNavigationEvents;
                    es.sendNavigationEvents = false;
                }
                else if (navSystem != null)
                {
                    navSystem.sendNavigationEvents = navWasEnabled;
                    navSystem = null;
                }
                else navSystem = null;
            }
            catch { navSystem = null; }
        }

        void AddLine(string text)
        {
            string plain = ChatFormat.StripSprites(text);
            lines.Add(new Line
            {
                Text = text,
                Plain = plain,
                Shadow = ChatFormat.ForShadow(plain),
                Time = Time.unscaledTime
            });
            int max = Mathf.Max(20, cfgMaxHistory.Value);
            if (lines.Count > max) lines.RemoveRange(0, lines.Count - max);
        }

        /// <summary>The text a renderer should draw for a line: sprite tags only survive with TextMeshPro.</summary>
        static string Shown(Line l) { return tmpActive ? l.Text : l.Plain; }

        public override void OnUpdate()
        {
            string s;
            while (ChatAPI.Incoming.TryDequeue(out s))
            {
                if (ReferenceEquals(s, ChatAPI.ClearToken)) { lines.Clear(); scroll = 0; }
                else AddLine(s);
            }
        }

        public override void OnLateUpdate()
        {
            // games love re-locking the cursor every frame
            if (ChatAPI.IsOpen && cfgUnlockCursor.Value)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            // the game may have swapped its EventSystem (scene load) while the chat is open
            if (ChatAPI.IsOpen && ChatAPI.BlockGameInput && UnityEngine.EventSystems.EventSystem.current != navSystem)
            {
                SetNavigationBlocked(false);
                SetNavigationBlocked(true);
            }

            if (useUgui)
            {
                if (ChatAPI.IsOpen) RefreshSuggestions();
                UpdateUgui();
            }
        }

        // ------------------------------------------------------------ input

        // The chat has no open key: the adapter calls ChatAPI.Open(). Everything below only runs while it is open.

        bool HasSel { get { return anchor != caret; } }
        int SelStart { get { return Mathf.Min(anchor, caret); } }
        int SelEnd { get { return Mathf.Max(anchor, caret); } }

        void ClampEdit()
        {
            if (input == null) input = "";
            caret = Mathf.Clamp(caret, 0, input.Length);
            anchor = Mathf.Clamp(anchor, 0, input.Length);
        }

        /// <summary>Moves the caret. extend = keep the anchor, so the text between them becomes selected.</summary>
        void SetCaret(int pos, bool extend)
        {
            caret = Mathf.Clamp(pos, 0, input.Length);
            if (!extend) anchor = caret;
            blinkEpoch = Time.unscaledTime;
        }

        void SetInput(string text, int caretPos)
        {
            input = text ?? "";
            SetCaret(caretPos, false);
        }

        void DeleteRange(int from, int to)
        {
            from = Mathf.Clamp(from, 0, input.Length);
            to = Mathf.Clamp(to, from, input.Length);
            if (to == from) return;
            input = input.Remove(from, to - from);
            SetCaret(from, false);
            historyIndex = -1;
        }

        string SelectedText { get { return HasSel ? input.Substring(SelStart, SelEnd - SelStart) : ""; } }

        static bool IsWordChar(char c) { return char.IsLetterOrDigit(c) || c == '_'; }

        /// <summary>Start of the word before i (Ctrl+Left, Ctrl+Backspace).</summary>
        int WordLeft(int i)
        {
            i = Mathf.Clamp(i, 0, input.Length);
            while (i > 0 && input[i - 1] == ' ') i--;
            if (i > 0)
            {
                bool w = IsWordChar(input[i - 1]);
                while (i > 0 && input[i - 1] != ' ' && IsWordChar(input[i - 1]) == w) i--;
            }
            return i;
        }

        /// <summary>Start of the next word after i (Ctrl+Right, Ctrl+Delete).</summary>
        int WordRight(int i)
        {
            int n = input.Length;
            i = Mathf.Clamp(i, 0, n);
            if (i < n)
            {
                bool w = IsWordChar(input[i]);
                while (i < n && input[i] != ' ' && IsWordChar(input[i]) == w) i++;
            }
            while (i < n && input[i] == ' ') i++;
            return i;
        }

        /// <summary>Double click: selects the word (or the run of spaces) under index i.</summary>
        void SelectWordAt(int i)
        {
            int n = input.Length;
            if (n == 0) { SetCaret(0, false); return; }
            i = Mathf.Clamp(i, 0, n - 1);

            int a = i, b = i;
            if (input[i] == ' ')
            {
                while (a > 0 && input[a - 1] == ' ') a--;
                while (b < n && input[b] == ' ') b++;
            }
            else
            {
                bool w = IsWordChar(input[i]);
                while (a > 0 && input[a - 1] != ' ' && IsWordChar(input[a - 1]) == w) a--;
                while (b < n && input[b] != ' ' && IsWordChar(input[b]) == w) b++;
            }
            anchor = a;
            SetCaret(b, true);
        }

        void Copy()
        {
            if (!HasSel) return;
            try { GUIUtility.systemCopyBuffer = SelectedText; } catch { }
        }

        void Paste()
        {
            try { Insert(GUIUtility.systemCopyBuffer); } catch { }
        }

        void HandleEvent(Event e)
        {
            if (!ChatAPI.IsOpen) return;

            switch (e.type)
            {
                case EventType.ScrollWheel:
                    scroll += e.delta.y < 0f ? 1 : -1;
                    e.Use();
                    return;

                case EventType.MouseDown:
                case EventType.MouseDrag:
                case EventType.MouseUp:
                    HandleMouse(e);
                    return;

                case EventType.KeyUp:
                    e.Use();   // typing is ours: nobody else's IMGUI gets to see it either
                    return;

                case EventType.KeyDown:
                    break;

                default:
                    return;
            }

            if (cfgDebug.Value)
                LoggerInstance.Msg("KeyDown key=" + e.keyCode + " char=" + (int)e.character + " ctrl=" + e.control + " alt=" + e.alt + " shift=" + e.shift);

            // The key press that opened the chat (Enter, T, /, ...) is still being delivered in the frame it opened in:
            // it must neither submit nor type anything.
            if (Time.frameCount <= openFrame)
            {
                if (e.character != '\0') swallowNext = false;   // that was the opener's character event, nothing left to swallow
                e.Use();
                return;
            }

            ClampEdit();

            // Ctrl/Cmd = shortcut. Not when Alt is down too: on Windows AltGr (needed for @, {, [ on many layouts) is Ctrl+Alt.
            bool ctrl = (e.control || e.command) && !e.alt;
            bool shift = e.shift;

            switch (e.keyCode)
            {
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    SubmitInput(); e.Use(); return;
                case KeyCode.Escape:
                    SetOpen(false, null); e.Use(); return;

                case KeyCode.UpArrow:
                    // while browsing the history Up/Down keep browsing it, even if the recalled line has suggestions
                    if (historyIndex != -1 || !MoveSuggestion(-1)) Recall(-1);
                    e.Use(); return;
                case KeyCode.DownArrow:
                    if (historyIndex != -1 || !MoveSuggestion(1)) Recall(1);
                    e.Use(); return;
                case KeyCode.PageUp:
                    scroll += Mathf.Max(1, cfgOpenLines.Value / 2); e.Use(); return;
                case KeyCode.PageDown:
                    scroll -= Mathf.Max(1, cfgOpenLines.Value / 2); e.Use(); return;

                case KeyCode.Tab:
                    AcceptSuggestion(); e.Use(); return;

                case KeyCode.Backspace:
                    if (HasSel) DeleteRange(SelStart, SelEnd);
                    else if (caret > 0) DeleteRange(ctrl ? WordLeft(caret) : caret - 1, caret);
                    e.Use(); return;
                case KeyCode.Delete:
                    if (HasSel) DeleteRange(SelStart, SelEnd);
                    else if (caret < input.Length) DeleteRange(caret, ctrl ? WordRight(caret) : caret + 1);
                    e.Use(); return;

                case KeyCode.LeftArrow:
                    if (!shift && HasSel) SetCaret(SelStart, false);
                    else SetCaret(ctrl ? WordLeft(caret) : caret - 1, shift);
                    e.Use(); return;
                case KeyCode.RightArrow:
                    if (!shift && HasSel) SetCaret(SelEnd, false);
                    else SetCaret(ctrl ? WordRight(caret) : caret + 1, shift);
                    e.Use(); return;
                case KeyCode.Home:
                    SetCaret(0, shift); e.Use(); return;
                case KeyCode.End:
                    SetCaret(input.Length, shift); e.Use(); return;

                case KeyCode.A:
                    if (ctrl) { anchor = 0; SetCaret(input.Length, true); e.Use(); return; }
                    break;
                case KeyCode.C:
                    if (ctrl) { Copy(); e.Use(); return; }
                    break;
                case KeyCode.X:
                    if (ctrl) { Copy(); DeleteRange(SelStart, SelEnd); e.Use(); return; }
                    break;
                case KeyCode.V:
                    if (ctrl) { Paste(); e.Use(); return; }
                    break;
                case KeyCode.Insert:
                    if (shift) { Paste(); e.Use(); return; }
                    if (ctrl) { Copy(); e.Use(); return; }
                    break;
            }

            // Drop the character event of the key that opened the chat, by timing, not by comparing characters:
            // on another keyboard layout (Russian, ...) the same physical key types a different character.
            if (swallowNext && Time.frameCount - openFrame > 1) swallowNext = false;
            if (swallowNext && e.character != '\0')
            {
                swallowNext = false;
                e.Use();
                return;
            }

            // Typed characters are collected here instead of via GUI.TextField (see DrawInput).
            if (!ctrl && e.character != '\0' && !char.IsControl(e.character))
                Insert(e.character.ToString());

            e.Use();   // whatever it was, the game's IMGUI does not get it
        }

        // ---- mouse: click / drag / double click / triple click in the input bar

        /// <summary>Where a screen position is relative to the typed text, in chat pixels (scroll included).</summary>
        bool InputTextX(Vector2 guiPos, out float textX)
        {
            textX = 0f;
            if (useUgui)
            {
                if (!uguiReady) return false;
                Vector2 sp = new Vector2(guiPos.x, Screen.height - guiPos.y);
                Vector2 local;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(uInputRect, sp, null, out local);
                textX = local.x - 4f + inputScroll;
                return RectTransformUtility.RectangleContainsScreenPoint(uInputRect, sp, null);
            }

            float k = Mathf.Max(0.01f, guiScale);
            Vector2 p = guiPos / k;
            textX = p.x - (imInput.x + 4f) + inputScroll;
            return imInput.Contains(p);
        }

        void HandleMouse(Event e)
        {
            // the game's IMGUI never sees clicks while the chat is open
            e.Use();
            if (e.button != 0) return;

            if (e.type == EventType.MouseUp) { mouseSelecting = false; return; }

            float x;
            bool inside = InputTextX(e.mousePosition, out x);

            if (e.type == EventType.MouseDown)
            {
                if (!inside) return;
                ClampEdit();
                mouseSelecting = true;
                int idx = HitTest(x);
                if (e.clickCount >= 3) { anchor = 0; SetCaret(input.Length, true); }
                else if (e.clickCount == 2) SelectWordAt(idx);
                else SetCaret(idx, e.shift);
            }
            else if (e.type == EventType.MouseDrag && mouseSelecting)
            {
                SetCaret(HitTest(x), true);   // keeps working outside the bar: x just goes beyond either end
            }
        }

        /// <summary>Index of the character boundary closest to x (chat pixels from the start of the text).</summary>
        int HitTest(float x)
        {
            int n = input.Length;
            if (n == 0 || x <= 0f) return 0;
            if (x >= PrefixWidth(n)) return n;

            int lo = 0, hi = n;   // width(lo) <= x < width(hi)
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (PrefixWidth(mid) <= x) lo = mid; else hi = mid;
            }
            return (x - PrefixWidth(lo)) < (PrefixWidth(hi) - x) ? lo : hi;
        }

        /// <summary>Width of input[0..count) with whichever renderer is active.</summary>
        float PrefixWidth(int count)
        {
            return useUgui && uguiReady ? PrefixWidthUi(count) : PrefixWidthGui(count);
        }

        /// <summary>Scrolls the typed text so the caret stays inside the bar (view = width of the visible text area).</summary>
        void UpdateInputScroll(float view)
        {
            float reserve = Mathf.Clamp(cfgFontSize.Value, 8, 64) * 0.6f + 2f;   // room for the end-of-line underscore
            float cx = PrefixWidth(caret);
            if (cx - inputScroll > view - reserve) inputScroll = cx - view + reserve;
            else if (cx - inputScroll < 0f) inputScroll = cx;

            float total = PrefixWidth(input.Length) + reserve;
            inputScroll = Mathf.Clamp(inputScroll, 0f, Mathf.Max(0f, total - view));
        }

        static readonly Color SelectionColor = new Color(0.25f, 0.5f, 1f, 0.55f);

        void Insert(string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\t') sb.Append(' ');
                else if (c == '\n') sb.Append(' ');
                else if (!char.IsControl(c)) sb.Append(c);   // also drops \r
            }
            text = sb.ToString();
            if (text.Length == 0) return;

            ClampEdit();
            if (HasSel) DeleteRange(SelStart, SelEnd);   // typing / pasting replaces the selection

            int room = MaxInput - input.Length;
            if (room <= 0) return;
            if (text.Length > room) text = text.Substring(0, room);

            input = input.Insert(caret, text);
            SetCaret(caret + text.Length, false);
            historyIndex = -1;
        }

        void SubmitInput()
        {
            string text = input ?? "";
            if (!cfgRichInput.Value) text = ChatFormat.Strip(text);
            text = text.Trim();

            if (text.Length > 0)
            {
                if (history.Count == 0 || history[history.Count - 1] != text) history.Add(text);
                if (history.Count > MaxSavedInputs) history.RemoveAt(0);
            }

            // close first: the handler then runs with the game getting its input back, and may even re-open the chat
            SetOpen(false, null);
            if (text.Length > 0) ChatAPI.Submit(text);
        }

        void Recall(int dir)
        {
            if (history.Count == 0) return;
            if (historyIndex == -1)
            {
                if (dir > 0) return;            // already at the line being typed
                draft = input;                  // keep it, Down at the end brings it back
                historyIndex = history.Count;
            }

            historyIndex = Mathf.Clamp(historyIndex + dir, 0, history.Count);
            if (historyIndex >= history.Count)
            {
                historyIndex = -1;
                SetInput(draft, (draft ?? "").Length);
            }
            else SetInput(history[historyIndex], history[historyIndex].Length);
        }

        // ------------------------------------------------------------ drawing

        void EnsureStyles()
        {
            if (lineStyle != null) return;

            measure = new GUIContent();

            lineStyle = new GUIStyle(GUI.skin.label);
            lineStyle.richText = true;
            lineStyle.wordWrap = true;
            lineStyle.alignment = TextAnchor.UpperLeft;
            lineStyle.margin = new RectOffset(0, 0, 0, 0);
            lineStyle.padding = new RectOffset(0, 0, 0, 0);
            lineStyle.normal.textColor = Color.white;

            shadowStyle = new GUIStyle(lineStyle);
            shadowStyle.normal.textColor = new Color(0.25f, 0.25f, 0.25f, 1f);

            inputStyle = new GUIStyle(lineStyle);
            inputStyle.richText = false;
            inputStyle.wordWrap = false;
            inputStyle.alignment = TextAnchor.MiddleLeft;
            inputStyle.clipping = TextClipping.Overflow;

            menuStyle = new GUIStyle(lineStyle);
            menuStyle.wordWrap = false;
            menuStyle.clipping = TextClipping.Overflow;
        }

        public override void OnGUI()
        {
            if (!ChatAPI.Enabled)
            {
                if (ChatAPI.IsOpen) SetOpen(false, null);
                return;
            }

            Event e = Event.current;
            HandleEvent(e);
            if (useUgui) return;   // uGUI draws the chat; IMGUI is only used for key events then

            if (e.type != EventType.Repaint && !ChatAPI.IsOpen) return;

            EnsureStyles();

            float s = Mathf.Max(0.5f, cfgScale.Value) * Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            guiScale = s;
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            try { DrawChat(Screen.width / s, Screen.height / s, e); }
            finally { GUI.matrix = oldMatrix; GUI.color = oldColor; }
        }

        // ------------------------------------------------------------ layout (shared by both renderers)

        const float SugPad = 4f;   // horizontal padding inside a suggestion row

        bool ShadowOn { get { return !string.Equals(cfgShadow.Value, "OFF", StringComparison.OrdinalIgnoreCase); } }

        bool SideRight { get { return string.Equals(cfgSide.Value, "RIGHT", StringComparison.OrdinalIgnoreCase); } }

        /// <summary>Width of the message list for a screen (or canvas) of the given width.</summary>
        float ChatWidthFor(float screenW) { return ClampWidth(screenW * cfgWidth.Value, screenW); }

        float Pad { get { return Mathf.Max(0f, cfgPadding.Value); } }

        /// <summary>Total gap to the chosen side edge / to the bottom edge: offset + padding.</summary>
        float GapX { get { return Mathf.Max(0f, cfgOffsetX.Value) + Pad; } }
        float GapY { get { return Mathf.Max(0f, cfgOffsetY.Value) + Pad; } }

        /// <summary>Min 160, max = what fits between the side gap and the far edge (which keeps its padding too).</summary>
        float ClampWidth(float w, float screenW)
        {
            float max = Mathf.Max(160f, screenW - GapX - Pad);
            return Mathf.Clamp(w, 160f, max);
        }

        /// <summary>Width of the input bar. InputWidthPercent = 0 means "same as the message list".</summary>
        float InputWidthFor(float screenW)
        {
            float pct = cfgInputWidth.Value > 0f ? cfgInputWidth.Value : cfgWidth.Value;
            return ClampWidth(screenW * pct, screenW);
        }

        /// <summary>X of a child of the given width inside a block of width blockW: flush with the chosen side.</summary>
        float AlignX(float blockW, float childW) { return SideRight ? blockW - childW : 0f; }

        /// <summary>Width of a text prefix. The trailing "|" keeps trailing spaces from being ignored.</summary>
        float PrefixWidthGui(int count)
        {
            count = Mathf.Clamp(count, 0, input.Length);
            if (count == 0) return 0f;
            EnsureStyles();
            measure.text = input.Substring(0, count) + "|";
            float a = inputStyle.CalcSize(measure).x;
            measure.text = "|";
            return a - inputStyle.CalcSize(measure).x;
        }

        void DrawChat(float sw, float sh, Event e)
        {
            int fs = Mathf.Clamp(cfgFontSize.Value, 8, 64);
            lineStyle.fontSize = fs;
            shadowStyle.fontSize = fs;
            inputStyle.fontSize = fs;
            menuStyle.fontSize = fs;

            float chatW = ChatWidthFor(sw);
            float inputW = InputWidthFor(sw);
            float blockW = Mathf.Max(chatW, inputW);
            float offX = GapX;
            float offY = GapY;

            float blockX = SideRight ? sw - offX - blockW : offX;
            float inputH = fs + 10f;
            float inputY = sh - offY - inputH;
            float bottom = inputY - 4f;

            bool open = ChatAPI.IsOpen;

            if (e.type == EventType.Repaint) DrawLines(blockX + AlignX(blockW, chatW), bottom, chatW, open);
            if (open) DrawInput(blockX + AlignX(blockW, inputW), inputY, inputW, inputH, blockX, blockW);
        }

        float Fade(float age)
        {
            float delay = cfgFadeDelay.Value;
            if (age < delay) return 1f;
            return Mathf.Clamp01(1f - (age - delay));   // 1 second fade-out
        }

        void DrawLines(float x, float bottom, float w, bool open)
        {
            int maxLines = Mathf.Max(1, open ? cfgOpenLines.Value : cfgClosedLines.Value);
            scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, lines.Count - maxLines));

            // Snap everything to whole SCREEN pixels (k = pixels per chat unit) and stack rows with integer
            // pixel math: a row's top is then exactly the next row's bottom, so no 1px gaps or dark seams.
            float k = Mathf.Max(0.01f, guiScale);
            x = Mathf.Round(x * k) / k;
            w = Mathf.Round(w * k) / k;
            int yPx = Mathf.RoundToInt(bottom * k);

            float now = Time.unscaledTime;
            float textW = w - 8f;
            int drawn = 0;

            for (int i = lines.Count - 1 - scroll; i >= 0 && drawn < maxLines; i--)
            {
                Line l = lines[i];
                float a = open ? 1f : Fade(now - l.Time);
                if (a <= 0f) break;   // older lines are even more faded

                measure.text = l.Plain;
                int hPx = Mathf.Max(1, Mathf.CeilToInt((lineStyle.CalcHeight(measure, textW) + 2f) * k - 0.001f));
                yPx -= hPx;
                float h = hPx / k;
                float y = yPx / k;

                GUI.color = new Color(0f, 0f, 0f, cfgOpacity.Value * a);
                GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);

                GUI.color = new Color(1f, 1f, 1f, a);
                if (ShadowOn) GUI.Label(new Rect(x + 5f, y + 2f, textW, h), l.Shadow, shadowStyle);  // drop shadow
                GUI.Label(new Rect(x + 4f, y + 1f, textW, h), l.Plain, lineStyle);

                drawn++;
            }
            GUI.color = Color.white;
        }

        void DrawInput(float x, float y, float w, float h, float blockX, float blockW)
        {
            RefreshSuggestions();
            imInput = new Rect(x, y, w, h);   // for mouse hit tests in HandleEvent
            if (Event.current.type != EventType.Repaint) return;

            ClampEdit();
            UpdateInputScroll(w - 8f);
            float textX = x + 4f - inputScroll;   // where the typed text starts on screen

            // the suggestion box lines up with where the typed text actually is on screen
            if (sugs.Count > 0) DrawSuggestions(textX, y, blockX, blockW);

            GUI.color = new Color(0f, 0f, 0f, Mathf.Clamp01(cfgOpacity.Value + 0.1f));
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.BeginGroup(new Rect(x + 4f, y, w - 8f, h));

            if (HasSel)
            {
                float a = PrefixWidthGui(SelStart), b = PrefixWidthGui(SelEnd);
                GUI.color = SelectionColor;
                GUI.DrawTexture(new Rect(-inputScroll + a, 3f, b - a, h - 6f), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            GUI.Label(new Rect(-inputScroll, 0f, 4000f, h), input, inputStyle);

            if (((int)((Time.unscaledTime - blinkEpoch) * 2f)) % 2 == 0)
            {
                float cx = PrefixWidthGui(caret) - inputScroll;
                if (caret >= input.Length && !HasSel)   // Minecraft-style underscore at the end
                    GUI.DrawTexture(new Rect(cx + 1f, h - 6f, inputStyle.fontSize * 0.6f, 2f), Texture2D.whiteTexture);
                else
                    GUI.DrawTexture(new Rect(cx, 3f, 1.5f, h - 6f), Texture2D.whiteTexture);
            }
            GUI.EndGroup();
        }

        // ------------------------------------------------------------ Brigadier tab completion

        void ClearSuggestions()
        {
            sugs.Clear();
            selectableCount = 0;
            suggestIndex = -1;
            sugStart = 0;
            sugRev++;
        }

        /// <summary>Makes text safe for rich text: "&lt;x&gt;" would otherwise be parsed as a tag.
        /// TextMeshPro has &lt;noparse&gt;; legacy Text / IMGUI get look-alike glyphs instead.</summary>
        static string Safe(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (tmpActive) return "<noparse>" + text + "</noparse>";
            return text.Replace('<', '\u2039').Replace('>', '\u203A');
        }

        /// <summary>Rich text for one row of the box: suggestion, hint or error.</summary>
        static string RowMarkup(Sug sg, bool selected)
        {
            if (sg.Error) return ChatFormat.Colorize(sg.Label, ChatFormat.Red);

            string label = selected
                ? ChatFormat.Bold(ChatFormat.Colorize(sg.Label, ChatFormat.Yellow))
                : ChatFormat.Colorize(sg.Label, sg.Selectable ? "#DDDDDD" : "#8A8A8A");
            if (!string.IsNullOrEmpty(sg.Hint))
                label += "   " + ChatFormat.Colorize(sg.Hint, selected ? "#AAAAAA" : "#7A7A7A");
            return label;
        }

        bool ErrorsEnabled { get { return cfgErrors.Value && ChatAPI.ShowSyntaxErrors; } }

        /// <summary>The box shows ONE of: suggestions (+ argument hints), or a syntax error. Never both.
        /// Priority: selectable suggestions > error > hints.</summary>
        void RefreshSuggestions()
        {
            if (input == lastInput && caret == lastCaret) return;
            lastInput = input;
            lastCaret = caret;
            ClearSuggestions();

            string prefix = ChatAPI.MatchPrefix(input);
            if (prefix == null) return;
            int plen = prefix.Length;
            if (caret < plen) return;

            string cmd = input.Substring(plen);
            int cursor = Mathf.Clamp(caret - plen, 0, cmd.Length);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenHints = new HashSet<string>();
            var literals = new List<Sug>();
            var hints = new List<Sug>();
            collectStart = -1;

            // one list for the player, built from every tree (earlier trees win on name clashes)
            foreach (var tree in ChatAPI.Trees)
                Collect(tree, prefix, cmd, cursor, seen, seenHints, literals, hints);

            literals.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));

            if (literals.Count > 0)
            {
                sugs.AddRange(literals);
                selectableCount = literals.Count;
                sugs.AddRange(hints);
                suggestIndex = 0;
                sugStart = collectStart >= 0 ? collectStart : plen;
            }
            else
            {
                // nothing left to complete: is the line wrong?
                Sug err = ErrorsEnabled ? FindError(prefix, cmd) : null;
                if (err != null)
                {
                    sugs.Add(err);
                    sugStart = err.Start;
                }
                else if (hints.Count > 0)
                {
                    sugs.AddRange(hints);
                    sugStart = collectStart >= 0 ? collectStart : plen;
                }
            }
            sugRev++;
        }

        /// <summary>The box lines up with the first thing that was added (earlier trees win).</summary>
        void NoteStart(int inputIndex) { if (collectStart < 0) collectStart = inputIndex; }

        void Collect(Brigadier.NET.CommandDispatcher<ChatSource> dispatcher, string prefix, string cmd, int cursor,
                     HashSet<string> seen, HashSet<string> seenHints, List<Sug> literals, List<Sug> hints)
        {
            try
            {
                int plen = prefix.Length;
                var source = new ChatSource(ChatAPI.LocalName);

                var parse = dispatcher.Parse(cmd, source);
                var ctx = parse.Context.FindSuggestionContext(cursor);

                int start = Mathf.Clamp(ctx.StartPos, 0, cursor);
                string partial = cmd.Substring(start, cursor - start);
                string head = cmd.Substring(0, start);
                string tail = cmd.Substring(cursor);

                var usages = dispatcher.GetSmartUsage(ctx.Parent, source);   // child node -> "name <next> <next>"

                foreach (var child in ctx.Parent.Children)
                {
                    if (!child.CanUse(source)) continue;

                    string usage;
                    if (!usages.TryGetValue(child, out usage)) usage = child.UsageText;

                    var lit = child as LiteralCommandNode<ChatSource>;
                    if (lit != null)
                    {
                        if (seen.Contains(lit.Literal)) continue;
                        if (!lit.Literal.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;

                        bool more = child.Children.Count > 0;
                        // fully typed leaf command: nothing left to complete
                        if (!more && string.Equals(lit.Literal, partial, StringComparison.OrdinalIgnoreCase)) continue;

                        string insert = lit.Literal + (more && !tail.StartsWith(" ") ? " " : "");
                        string branch = usage != null && usage.StartsWith(lit.Literal)
                            ? usage.Substring(lit.Literal.Length).Trim() : "";

                        seen.Add(lit.Literal);
                        NoteStart(plen + start);
                        literals.Add(new Sug
                        {
                            Label = Safe(lit.Literal),
                            Hint = Safe(branch),
                            Apply = prefix + head + insert + tail,
                            Caret = plen + head.Length + insert.Length,
                            Selectable = true,
                            Start = plen + start
                        });
                    }
                    else
                    {
                        // argument node: show the branch as a (non-selectable) hint, e.g. "<x> <y>"
                        string label = Safe(usage);
                        if (seenHints.Add(label))
                        {
                            NoteStart(plen + start);
                            hints.Add(new Sug { Label = label, Selectable = false, Start = plen + start });
                        }
                    }
                }

                // values from custom suggestion providers (enums, player names, ...).
                // Not dispatcher.GetCompletionSuggestions: Brigadier asks EVERY child node there and ignores
                // Requires, so a command hidden for this source (.Requires(_ => inRoom)) would come back anyway.
                string truncated = parse.Reader.String.Substring(0, cursor);
                string truncatedLower = truncated.ToLowerInvariant();
                foreach (var node in ctx.Parent.Children)
                {
                    if (!node.CanUse(source)) continue;
                    try
                    {
                        var task = node.ListSuggestions(parse.Context.Build(truncated),
                            new Brigadier.NET.Suggestion.SuggestionsBuilder(truncated, truncatedLower, start));
                        if (!task.IsCompleted) continue;

                        foreach (var sug in task.Result.List)
                        {
                            if (!seen.Add(sug.Text)) continue;
                            NoteStart(plen + sug.Range.Start);
                            literals.Add(new Sug
                            {
                                Label = Safe(sug.Text),
                                Apply = prefix + sug.Apply(cmd),
                                Caret = plen + sug.Range.Start + sug.Text.Length,
                                Selectable = true,
                                Start = plen + sug.Range.Start
                            });
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ syntax errors

        // Brigadier appends " at position N: ...<--[HERE]" to its messages; the box only wants the first part.
        static readonly Regex ErrorContext = new Regex(@"\s+at position \d+:.*$", RegexOptions.Singleline);

        internal static string CleanError(string message)
        {
            if (string.IsNullOrEmpty(message)) return "";
            return ErrorContext.Replace(message, "").Replace("<--[HERE]", "").Trim();
        }

        /// <summary>
        /// Minecraft-style error for the whole line, or null if some tree accepts it. Only parses, never executes.
        ///   - nothing matched at all           -> Unknown command
        ///   - an argument failed to parse      -> the parser's own message (Expected float, ...)
        ///   - no branch accepts the next word  -> Unknown argument
        ///   - input left after a finished path -> Unexpected argument (too many arguments)
        /// An unfinished command is NOT an error (the hint row already shows what comes next), and trailing
        /// spaces are not either (the next argument is just being typed).
        /// </summary>
        Sug FindError(string prefix, string cmd)
        {
            int plen = prefix.Length;
            var source = new ChatSource(ChatAPI.LocalName);
            Sug best = null;
            int bestPos = -1;

            foreach (var tree in ChatAPI.Trees)
            {
                try
                {
                    if (tree.GetRoot().Children.Count == 0) continue;   // an empty tree knows nothing, so it cannot object

                    var parse = tree.Parse(cmd, source);

                    int cur = Mathf.Clamp(parse.Reader.Cursor, 0, cmd.Length);
                    string rest = cmd.Substring(cur).TrimStart();
                    if (rest.Length == 0) return null;             // fully read: this tree accepts the line

                    int sp = rest.IndexOf(' ');
                    string token = sp >= 0 ? rest.Substring(0, sp) : rest;
                    int pos = cmd.Length - rest.Length;            // where the offending word starts

                    string message;
                    if (parse.Context.Range.IsEmpty)
                    {
                        if (!ChatAPI.ShowUnknownCommandErrors) continue;
                        message = "Unknown command '" + token + "'";
                    }
                    else
                    {
                        string typeError = null;                   // the first non-"Expected literal" failure
                        foreach (var ex in parse.Exceptions.Values)
                        {
                            string m = CleanError(ex.Message);
                            if (m.Length == 0 || m.StartsWith("Expected literal", StringComparison.OrdinalIgnoreCase)) continue;
                            typeError = m;
                            break;
                        }

                        if (typeError != null) message = typeError;
                        else if (parse.Exceptions.Count > 0) message = "Unknown argument '" + token + "'";
                        else message = "Unexpected argument '" + token + "'";
                    }

                    if (pos > bestPos)   // the tree that got furthest knows best what went wrong
                    {
                        bestPos = pos;
                        best = new Sug { Label = Safe(message), Error = true, Selectable = false, Start = plen + pos };
                    }
                }
                catch { }
            }
            return best;
        }

        // ------------------------------------------------------------ suggestion navigation

        /// <summary>Up/Down inside the suggestion box. Returns false when there is nothing to move through.</summary>
        bool MoveSuggestion(int dir)
        {
            if (selectableCount == 0) return false;
            suggestIndex = (suggestIndex + dir + selectableCount) % selectableCount;
            sugRev++;
            return true;
        }

        /// <summary>Tab: insert the highlighted suggestion. The box then refreshes to show the next level.</summary>
        void AcceptSuggestion()
        {
            if (selectableCount == 0) return;
            Sug s = sugs[Mathf.Clamp(suggestIndex, 0, selectableCount - 1)];
            SetInput(s.Apply, s.Caret);
            historyIndex = -1;
        }

        /// <summary>IMGUI box. textX = where the typed text starts on screen (already scrolled);
        /// the box lines up with the word at sugStart and is kept inside [blockX, blockX + blockW].</summary>
        void DrawSuggestions(float textX, float inputY, float blockX, float blockW)
        {
            int total = sugs.Count;
            int rows = Mathf.Min(total, 8);
            int start = suggestIndex < rows ? 0 : suggestIndex - rows + 1;   // keep the selection visible
            float rowH = menuStyle.fontSize + 4f;

            float widest = 0f;
            for (int i = 0; i < rows; i++)
            {
                Sug sg = sugs[start + i];
                measure.text = sg.Label + (string.IsNullOrEmpty(sg.Hint) ? "" : "   " + sg.Hint);
                widest = Mathf.Max(widest, inputStyle.CalcSize(measure).x);
            }
            float boxW = Mathf.Min(blockW, Mathf.Max(160f, widest + SugPad * 2f + 20f));

            float wordX = textX + PrefixWidthGui(sugStart);
            float boxX = Mathf.Clamp(wordX - SugPad, blockX, Mathf.Max(blockX, blockX + blockW - boxW));
            float top = inputY - 2f - rowH * rows;

            GUI.color = new Color(0f, 0f, 0f, Mathf.Clamp01(cfgOpacity.Value + 0.2f));
            GUI.DrawTexture(new Rect(boxX, top, boxW, rowH * rows), Texture2D.whiteTexture);

            for (int i = 0; i < rows; i++)
            {
                int idx = start + i;
                Sug sg = sugs[idx];
                bool selected = sg.Selectable && idx == suggestIndex;
                float ry = top + i * rowH;

                if (selected)   // highlight bar behind the current choice
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.22f);
                    GUI.DrawTexture(new Rect(boxX, ry, boxW, rowH), Texture2D.whiteTexture);
                }
                GUI.color = Color.white;

                GUI.Label(new Rect(boxX + SugPad, ry + 2f, boxW - SugPad * 2f, rowH), RowMarkup(sg, selected), menuStyle);
            }
            GUI.color = Color.white;
        }
    }
}
