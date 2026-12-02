using System;
using System.Collections.Generic;
using Brigadier.NET.Tree;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(UniversalChat.ChatMod), "UniversalChat", "1.0.0", "nukcat")]
// No [assembly: MelonGame] on purpose -> loads in any game.

namespace UniversalChat
{
    public partial class ChatMod : MelonMod
    {
        internal static ChatMod Instance;

        class Line { public string Text; public string Shadow; public float Time; }

        readonly List<Line> lines = new List<Line>();
        readonly List<string> history = new List<string>();
        int historyIndex = -1;
        string input = "";
        int scroll;
        int openFrame;
        char swallowChar;
        CursorLockMode savedLock;
        bool savedVisible;

        // tab completion
        class Sug
        {
            public string Label;       // what is shown
            public string Hint;        // dim "what comes next" text
            public string Apply;       // full input after accepting
            public int Caret;          // caret position after accepting
            public bool Selectable;    // false = just a hint row (e.g. an argument placeholder)
        }

        readonly List<Sug> sugs = new List<Sug>();   // selectable entries first, then hint rows
        int selectableCount;
        int suggestIndex = -1;
        int suggestionStart = 0;
        string lastInput;
        int lastCaret = -1;
        int caret;

        // prefs
        MelonPreferences_Entry<KeyCode> cfgOpenKey;
        MelonPreferences_Entry<string> cfgName;
        MelonPreferences_Entry<int> cfgFontSize;
        MelonPreferences_Entry<float> cfgScale;
        MelonPreferences_Entry<float> cfgWidth;
        MelonPreferences_Entry<float> cfgOpacity;
        MelonPreferences_Entry<float> cfgFadeDelay;
        MelonPreferences_Entry<int> cfgClosedLines;
        MelonPreferences_Entry<int> cfgOpenLines;
        MelonPreferences_Entry<int> cfgMaxHistory;
        MelonPreferences_Entry<bool> cfgUnlockCursor;
        MelonPreferences_Entry<bool> cfgRichInput;
        MelonPreferences_Entry<bool> cfgDebug;
        MelonPreferences_Entry<string> cfgRenderer;
        bool useUgui;

        GUIStyle lineStyle, shadowStyle, inputStyle, menuStyle;
        GUIContent measure;

        public override void OnInitializeMelon()
        {
            Instance = this;

            var cat = MelonPreferences.CreateCategory("UniversalChat");
            cfgOpenKey      = cat.CreateEntry("OpenKey", KeyCode.T);
            cfgName         = cat.CreateEntry("PlayerName", "Player");
            cfgFontSize     = cat.CreateEntry("FontSize", 16);
            cfgScale        = cat.CreateEntry("Scale", 1f);
            cfgWidth        = cat.CreateEntry("WidthPercent", 0.4f);
            cfgOpacity      = cat.CreateEntry("BackgroundOpacity", 0.5f);
            cfgFadeDelay    = cat.CreateEntry("FadeDelaySeconds", 8f);
            cfgClosedLines  = cat.CreateEntry("VisibleLinesClosed", 10);
            cfgOpenLines    = cat.CreateEntry("VisibleLinesOpen", 20);
            cfgMaxHistory   = cat.CreateEntry("MaxHistory", 200);
            cfgUnlockCursor = cat.CreateEntry("UnlockCursorWhileOpen", true);
            cfgRichInput    = cat.CreateEntry("AllowRichTextInput", false);
            cfgDebug        = cat.CreateEntry("DebugInput", false);
            cfgRenderer     = cat.CreateEntry("Renderer", "UGUI");   // "UGUI" or "IMGUI"

            ChatAPI.LocalName = cfgName.Value;
            useUgui = string.Equals(cfgRenderer.Value, "UGUI", StringComparison.OrdinalIgnoreCase);

        }

        // ------------------------------------------------------------ state

        internal void SetOpen(bool open)
        {
            if (ChatAPI.IsOpen == open) return;
            if (open && (!ChatAPI.Enabled || !ChatAPI.CanOpen())) return;

            ChatAPI.IsOpen = open;
            scroll = 0;
            ClearSuggestions();
            lastInput = null;

            if (open)
            {
                openFrame = Time.frameCount;
                input = "";
                caret = 0;
                historyIndex = -1;
                string k = cfgOpenKey.Value.ToString();
                swallowChar = k.Length == 1 ? char.ToLowerInvariant(k[0]) : '\0';

                savedLock = Cursor.lockState;
                savedVisible = Cursor.visible;
                if (cfgUnlockCursor.Value) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            }
            else if (cfgUnlockCursor.Value)
            {
                Cursor.lockState = savedLock;
                Cursor.visible = savedVisible;
            }

            ChatAPI.RaiseOpenState(open);
        }

        void AddLine(string text)
        {
            lines.Add(new Line
            {
                Text = text,
                Shadow = ChatFormat.StripColors(text),
                Time = Time.unscaledTime
            });
            int max = Mathf.Max(20, cfgMaxHistory.Value);
            if (lines.Count > max) lines.RemoveRange(0, lines.Count - max);
        }

        public override void OnUpdate()
        {
            if (ChatAPI.ClearRequested) { ChatAPI.ClearRequested = false; lines.Clear(); scroll = 0; }
            string s;
            while (ChatAPI.Incoming.TryDequeue(out s)) AddLine(s);
        }

        public override void OnLateUpdate()
        {
            // games love re-locking the cursor every frame
            if (ChatAPI.IsOpen && cfgUnlockCursor.Value)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            if (useUgui)
            {
                if (ChatAPI.IsOpen) RefreshSuggestions();
                UpdateUgui();
            }
        }

        // ------------------------------------------------------------ input

        void HandleKeys(Event e)
        {
            if (cfgDebug.Value && e.type == EventType.KeyDown)
                LoggerInstance.Msg("KeyDown key=" + e.keyCode + " char=" + (int)e.character + " open=" + ChatAPI.IsOpen);

            if (e.type == EventType.ScrollWheel && ChatAPI.IsOpen)
            {
                scroll += e.delta.y < 0f ? 1 : -1;
                e.Use();
                return;
            }

            if (e.type != EventType.KeyDown) return;

            if (!ChatAPI.IsOpen)
            {
                if (e.keyCode == cfgOpenKey.Value)
                {
                    SetOpen(true);
                    if (ChatAPI.IsOpen) e.Use();
                }
                return;
            }

            switch (e.keyCode)
            {
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    SubmitInput(); e.Use(); return;
                case KeyCode.Escape:
                    SetOpen(false); e.Use(); return;
                case KeyCode.UpArrow:
                    if (!MoveSuggestion(-1)) Recall(-1);
                    e.Use(); return;
                case KeyCode.DownArrow:
                    if (!MoveSuggestion(1)) Recall(1);
                    e.Use(); return;
                case KeyCode.Tab:
                    AcceptSuggestion(); e.Use(); return;
                case KeyCode.Backspace:
                    if (caret > 0 && caret <= input.Length) { input = input.Remove(caret - 1, 1); caret--; }
                    e.Use(); return;
                case KeyCode.Delete:
                    if (caret < input.Length) input = input.Remove(caret, 1);
                    e.Use(); return;
                case KeyCode.LeftArrow:
                    caret = Mathf.Max(0, caret - 1); e.Use(); return;
                case KeyCode.RightArrow:
                    caret = Mathf.Min(input.Length, caret + 1); e.Use(); return;
                case KeyCode.Home:
                    caret = 0; e.Use(); return;
                case KeyCode.End:
                    caret = input.Length; e.Use(); return;
                case KeyCode.V:
                    if (e.control || e.command) { try { Insert(GUIUtility.systemCopyBuffer); } catch { } e.Use(); return; }
                    break;
            }

            // The key that opened the chat also produces a character event; don't type it.
            if (swallowChar != '\0' && e.character != '\0' &&
                char.ToLowerInvariant(e.character) == swallowChar &&
                Time.frameCount - openFrame <= 1)
            {
                e.Use();
                swallowChar = '\0';
                return;
            }

            // Typed characters are collected here instead of via GUI.TextField (see DrawInput).
            if (e.character != '\0' && !char.IsControl(e.character))
            {
                Insert(e.character.ToString());
                e.Use();
            }
        }

        void Insert(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            text = text.Replace("\r", "").Replace("\n", " ");
            int room = 256 - input.Length;
            if (room <= 0) return;
            if (text.Length > room) text = text.Substring(0, room);
            caret = Mathf.Clamp(caret, 0, input.Length);
            input = input.Insert(caret, text);
            caret += text.Length;
        }

        void SubmitInput()
        {
            string text = input ?? "";
            if (!cfgRichInput.Value) text = ChatFormat.Strip(text);
            text = text.Trim();

            if (text.Length > 0)
            {
                if (history.Count == 0 || history[history.Count - 1] != text) history.Add(text);
                if (history.Count > 50) history.RemoveAt(0);
                ChatAPI.Submit(text);
            }
            SetOpen(false);
        }

        void Recall(int dir)
        {
            if (history.Count == 0) return;
            if (historyIndex == -1) historyIndex = history.Count;
            historyIndex = Mathf.Clamp(historyIndex + dir, 0, history.Count);
            if (historyIndex >= history.Count) { historyIndex = -1; input = ""; }
            else input = history[historyIndex];
            caret = input.Length;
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
                if (ChatAPI.IsOpen) SetOpen(false);
                return;
            }

            Event e = Event.current;
            HandleKeys(e);
            if (useUgui) return;   // uGUI draws the chat; IMGUI is only used for key events then

            if (e.type != EventType.Repaint && !ChatAPI.IsOpen) return;

            EnsureStyles();

            float s = Mathf.Max(0.5f, cfgScale.Value) * Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            try { DrawChat(Screen.width / s, Screen.height / s, e); }
            finally { GUI.matrix = oldMatrix; GUI.color = oldColor; }
        }

        void DrawChat(float sw, float sh, Event e)
        {
            int fs = Mathf.Clamp(cfgFontSize.Value, 8, 64);
            lineStyle.fontSize = fs;
            shadowStyle.fontSize = fs;
            inputStyle.fontSize = fs;
            menuStyle.fontSize = fs;

            float margin = 8f;
            float w = Mathf.Clamp(sw * cfgWidth.Value, 320f, 960f);
            float inputH = fs + 10f;
            float inputY = sh - margin - inputH;
            float bottom = inputY - 4f;

            bool open = ChatAPI.IsOpen;

            if (e.type == EventType.Repaint) DrawLines(margin, bottom, w, open);
            if (open) DrawInput(margin, inputY, w, inputH);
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

            float now = Time.unscaledTime;
            float textW = w - 8f;
            float y = bottom;
            int drawn = 0;

            for (int i = lines.Count - 1 - scroll; i >= 0 && drawn < maxLines; i--)
            {
                Line l = lines[i];
                float a = open ? 1f : Fade(now - l.Time);
                if (a <= 0f) break;   // older lines are even more faded

                measure.text = l.Text;
                float h = lineStyle.CalcHeight(measure, textW) + 2f;
                y -= h;

                GUI.color = new Color(0f, 0f, 0f, cfgOpacity.Value * a);
                GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);

                GUI.color = new Color(1f, 1f, 1f, a);
                GUI.Label(new Rect(x + 5f, y + 2f, textW, h), l.Shadow, shadowStyle);  // drop shadow
                GUI.Label(new Rect(x + 4f, y + 1f, textW, h), l.Text, lineStyle);

                drawn++;
            }
            GUI.color = Color.white;
        }

        void DrawInput(float x, float y, float w, float h)
        {
            RefreshSuggestions();
            if (Event.current.type != EventType.Repaint) return;

            if (sugs.Count > 0) DrawSuggestions(x, y, w);

            GUI.color = new Color(0f, 0f, 0f, Mathf.Clamp01(cfgOpacity.Value + 0.1f));
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
            GUI.color = Color.white;

            caret = Mathf.Clamp(caret, 0, input.Length);
            measure.text = input.Substring(0, caret);
            float caretX = caret == 0 ? 0f : inputStyle.CalcSize(measure).x;
            float offset = Mathf.Max(0f, caretX - (w - 20f));   // scroll long lines

            GUI.BeginGroup(new Rect(x + 4f, y, w - 8f, h));
            GUI.Label(new Rect(-offset, 0f, 4000f, h), input, inputStyle);
            if (((int)(Time.unscaledTime * 2f)) % 2 == 0)
            {
                if (caret >= input.Length)   // Minecraft-style underscore at the end
                    GUI.DrawTexture(new Rect(caretX - offset + 1f, h - 6f, inputStyle.fontSize * 0.6f, 2f), Texture2D.whiteTexture);
                else
                    GUI.DrawTexture(new Rect(caretX - offset, 3f, 1.5f, h - 6f), Texture2D.whiteTexture);
            }
            GUI.EndGroup();
        }

        // ------------------------------------------------------------ Brigadier tab completion

        void ClearSuggestions()
        {
            sugs.Clear();
            selectableCount = 0;
            suggestIndex = -1;
            sugRev++;
        }

        /// <summary>Makes text safe for Unity rich text: "&lt;x&gt;" would otherwise be parsed as a tag.</summary>
        static string Safe(string text)
        {
            return string.IsNullOrEmpty(text) ? text : text.Replace('<', '\u2039').Replace('>', '\u203A');
        }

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
            suggestionStart = plen;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenHints = new HashSet<string>();
            var literals = new List<Sug>();
            var hints = new List<Sug>();

            // one list for the player, built from every tree (earlier trees win on name clashes)
            foreach (var tree in ChatAPI.Trees)
                Collect(tree, prefix, cmd, cursor, seen, seenHints, literals, hints);

            literals.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));

            sugs.AddRange(literals);
            selectableCount = literals.Count;
            sugs.AddRange(hints);
            suggestIndex = selectableCount > 0 ? 0 : -1;
            sugRev++;
        }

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
                suggestionStart = plen + start;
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
                        literals.Add(new Sug
                        {
                            Label = Safe(lit.Literal),
                            Hint = Safe(branch),
                            Apply = prefix + head + insert + tail,
                            Caret = plen + head.Length + insert.Length,
                            Selectable = true
                        });
                    }
                    else
                    {
                        // argument node: show the branch as a (non-selectable) hint, e.g. "<x> <y>"
                        string label = Safe(usage);
                        if (seenHints.Add(label))
                            hints.Add(new Sug { Label = label, Selectable = false });
                    }
                }

                // values from custom suggestion providers (enums, player names, ...)
                var task = dispatcher.GetCompletionSuggestions(parse, cursor);
                if (task.IsCompleted)
                {
                    foreach (var sug in task.Result.List)
                    {
                        if (!seen.Add(sug.Text)) continue;
                        literals.Add(new Sug
                        {
                            Label = Safe(sug.Text),
                            Apply = prefix + sug.Apply(cmd),
                            Caret = plen + sug.Range.Start + sug.Text.Length,
                            Selectable = true
                        });
                    }
                }
            }
            catch { }
        }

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
            input = s.Apply;
            caret = Mathf.Clamp(s.Caret, 0, input.Length);
        }

        void DrawSuggestions(float x, float inputY, float w)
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
            float boxW = Mathf.Min(w, Mathf.Max(160f, widest + 32f));
            float top = inputY - 2f - rowH * rows;

            float prefixWidth = inputStyle.CalcSize(
                new GUIContent(input.Substring(0, Mathf.Clamp(suggestionStart, 0, input.Length)))
            ).x;

            float caretX = inputStyle.CalcSize(
                new GUIContent(input.Substring(0, Mathf.Clamp(caret, 0, input.Length)))
            ).x;

            float offset = Mathf.Max(0f, caretX - (w - 20f));

            float boxX = x + 4f + prefixWidth - offset;

            boxW = Mathf.Clamp(widest + 32f, 80f, Mathf.Max(80f, x + w - boxX));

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

                string label = selected
                    ? ChatFormat.Bold(ChatFormat.Colorize(sg.Label, ChatFormat.Yellow))
                    : ChatFormat.Colorize(sg.Label, sg.Selectable ? "#DDDDDD" : "#8A8A8A");
                if (!string.IsNullOrEmpty(sg.Hint))
                    label += "   " + ChatFormat.Colorize(sg.Hint, selected ? "#AAAAAA" : "#7A7A7A");

                GUI.Label(new Rect(boxX + 6f, ry + 2f, boxW - 12f, rowH), label, menuStyle);
            }
            GUI.color = Color.white;
        }
    }
}
