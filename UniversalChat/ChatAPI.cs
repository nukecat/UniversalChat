using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Brigadier.NET;
using Brigadier.NET.Exceptions;
using MelonLoader;
using UnityEngine;

namespace UniversalChat
{
    /// <summary>The "source" every Brigadier command runs with (like Minecraft's CommandSource).</summary>
    public class ChatSource
    {
        public string Name { get; private set; }
        public ChatSource(string name) { Name = name; }

        /// <summary>Print a line (Unity rich text allowed).</summary>
        public void Reply(string richText) { ChatAPI.Print(richText); }

        public void Error(string text) { ChatAPI.Print(ChatFormat.Colorize(text, ChatFormat.Red)); }

        internal bool Forwarded;

        /// <summary>Call inside Executes to hand the line to the adapter (e.g. the server) after all, as if no
        /// local command had matched. Lets a command be local only for some inputs.</summary>
        public void Forward() { Forwarded = true; }
    }

    /// <summary>Public surface of UniversalChat. Adapter mods only ever talk to this class.</summary>
    public static class ChatAPI
    {
        internal static readonly ConcurrentQueue<string> Incoming = new ConcurrentQueue<string>();

        /// <summary>Queued by <see cref="Clear"/>. Compared by reference, so it is ordered correctly against Print calls.</summary>
        internal static readonly string ClearToken = new string('\0', 1);

        // ---------- commands (Brigadier) ----------

        static readonly List<CommandDispatcher<ChatSource>> trees = new List<CommandDispatcher<ChatSource>>();

        /// <summary>The default command tree for the SHAPE of server / game commands. Only <see cref="Commands"/> is
        /// ever executed; this one is used ONLY for suggestions and errors, the chat never runs or validates it. Describe the shape of your commands, e.g.
        /// Dispatcher.Register(l => l.Literal("tp").Then(a => a.Argument("x", Arguments.Float()))).</summary>
        public static readonly CommandDispatcher<ChatSource> Dispatcher = new CommandDispatcher<ChatSource>();

        /// <summary>LOCAL commands: unlike every other tree, the chat itself executes these, so any mod can add
        /// commands with only UniversalChat as a dependency (no adapter, no game code). Register with Executes:
        /// ChatAPI.Commands.Register(l => l.Literal("heal").Executes(c => { c.Source.Reply("ok"); return 1; })).
        /// It is one shared Brigadier tree, so registering under an existing literal MERGES: another mod can add
        /// a subcommand to /foo, and the same argument name keeps the first type that was registered.
        ///
        /// A line runs locally only when this tree matches the WHOLE line and ends on a node with Executes.
        /// Everything else goes on to MessageSubmitted, so one command can have local and server branches
        /// (local /foo bar, server /foo baz). If both define exactly the same path, the local one wins.</summary>
        public static readonly CommandDispatcher<ChatSource> Commands = new CommandDispatcher<ChatSource>();

        // local commands come first so they win suggestion order too
        static ChatAPI() { trees.Add(Commands); trees.Add(Dispatcher); }

        /// <summary>Adds another tree for suggestions (e.g. one synced from a server, or your own local
        /// commands). Earlier trees win on name clashes.</summary>
        public static void AddTree(CommandDispatcher<ChatSource> tree)
        {
            if (tree != null && !trees.Contains(tree)) trees.Add(tree);
        }

        /// <summary>Removes a tree added with <see cref="AddTree"/> (the default tree stays).</summary>
        public static void RemoveTree(CommandDispatcher<ChatSource> tree)
        {
            if (tree != null && tree != Dispatcher) trees.Remove(tree);
        }

        internal static CommandDispatcher<ChatSource>[] Trees { get { return trees.ToArray(); } }

        /// <summary>Show red syntax errors in the suggestion box (wrong argument type, unknown argument, too many
        /// arguments) when there is nothing left to suggest. Parse only: nothing is ever executed, and the line is
        /// still sent. Default true.</summary>
        public static bool ShowSyntaxErrors = true;

        /// <summary>Also report "Unknown command" when NO tree knows the first word. Set false if your trees only
        /// describe some of the game's commands (e.g. the server has more than you registered), so unlisted commands
        /// are not marked wrong. Errors inside commands that ARE in a tree stay on. Default true.</summary>
        public static bool ShowUnknownCommandErrors = true;

        // ---------- fonts and icons (uGUI renderer) ----------

        static int _fontRev;
        static Font _font;
        static object _tmpFont, _tmpSprites;
        internal static int FontRevision { get { return _fontRev; } }

        /// <summary>Font for the legacy UI Text engine: any UnityEngine.Font, e.g. one taken from the game.
        /// null = built-in font. Ignored when the chat renders with TextMeshPro.</summary>
        public static Font Font { get { return _font; } set { _font = value; _fontRev++; } }

        /// <summary>TextMeshPro font asset (a TMP_FontAsset) to draw the chat with, e.g. the game's own.
        /// null = TextMeshPro's default. Typed as object so an adapter without its own TMP reference can still
        /// pass it along; anything that is not a TMP_FontAsset is ignored.</summary>
        public static object TmpFont { get { return _tmpFont; } set { _tmpFont = value; _fontRev++; } }

        /// <summary>TextMeshPro sprite asset (a TMP_SpriteAsset) that &lt;sprite=N&gt; / &lt;sprite name="x"&gt;
        /// tags in chat lines are looked up in, e.g. the game's icon atlas. null = TextMeshPro's default.
        /// Icons need the TextMeshPro engine: legacy Text and IMGUI cannot draw them, the tags are removed there.</summary>
        public static object TmpSpriteAsset { get { return _tmpSprites; } set { _tmpSprites = value; _fontRev++; } }

        // ---------- state / hooks ----------

        /// <summary>True while the input bar is open.</summary>
        public static bool IsOpen { get; internal set; }

        /// <summary>While the chat is open, hide keyboard and mouse input from the game: every legacy
        /// <c>UnityEngine.Input</c> query (GetKey*, GetButton*, GetAxis*, GetMouseButton*, anyKey, inputString, ...)
        /// answers "nothing pressed", the IMGUI key events are consumed, and EventSystem navigation is switched off.
        /// Default true (config: BlockGameInput). Games on the new Input System, Rewired etc. are not covered by this:
        /// patch them with <see cref="InputBlocked"/>.</summary>
        public static bool BlockGameInput = true;

        /// <summary>True when the game should currently see no input (the chat is open and <see cref="BlockGameInput"/> is on).
        /// Use it in your own patches for input systems UniversalChat cannot reach.</summary>
        public static bool InputBlocked { get { return IsOpen && BlockGameInput; } }

        /// <summary>Master switch. Set false to hide chat entirely (e.g. in menus).</summary>
        public static bool Enabled = true;

        /// <summary>Return false to prevent the chat from opening (e.g. not in gameplay). Applies to every <see cref="Open()"/>.</summary>
        public static Func<bool> CanOpen = () => true;

        /// <summary>Name used for local echo / command source when the adapter doesn't set one.</summary>
        public static string LocalName = "Player";

        /// <summary>string.Format pattern: {0} = sender, {1} = message. Unity rich text allowed.</summary>
        public static string MessageFormat = "<b>[{0}]</b> {1}";

        /// <summary>Raised for EVERY submitted line, untouched: chat, commands, anything. The chat does not run
        /// or check commands, the adapter decides what each line is and what to do. No subscriber = local echo.</summary>
        public static event Action<string> MessageSubmitted;

        static string _prefix = "/";

        /// <summary>Where command text starts (default "/"). Only used to know when to show suggestions;
        /// what a line means is up to the adapter.</summary>
        public static string CommandPrefix
        {
            get { return _prefix; }
            set { _prefix = string.IsNullOrWhiteSpace(value) ? "/" : value.Trim(); }
        }

        internal static string MatchPrefix(string text)
        {
            return !string.IsNullOrEmpty(text) && text.StartsWith(_prefix, StringComparison.Ordinal) ? _prefix : null;
        }

        /// <summary>Raised when the input bar opens/closes.</summary>
        public static event Action<bool> OpenStateChanged;

        // ---------- output ----------

        /// <summary>Adds a raw line (Unity rich text allowed). Thread-safe.</summary>
        public static void Print(string richText)
        {
            if (richText != null) Incoming.Enqueue(richText);
        }

        /// <summary>Adds a formatted "[sender] message" line. Thread-safe.</summary>
        public static void Receive(string sender, string message)
        {
            Print(string.Format(MessageFormat, sender, message));
        }

        /// <summary>Coloured system line.</summary>
        public static void Info(string message, string hexColor = ChatFormat.Yellow)
        {
            Print(ChatFormat.Colorize(message, hexColor));
        }

        /// <summary>Removes every line printed before this call (lines printed after it stay).</summary>
        public static void Clear() { Incoming.Enqueue(ClearToken); }

        // ---------- control ----------

        /// <summary>Opens the input bar. The chat has no open key of its own: the adapter decides which key, button
        /// or game event calls this (see ExampleAdapter). The character event that belongs to the key press that
        /// triggered it is swallowed automatically.</summary>
        public static void Open()  { if (ChatMod.Instance != null) ChatMod.Instance.SetOpen(true, null); }

        /// <summary>Opens the input bar with some text already typed, e.g. Open("/") for a command key.</summary>
        public static void Open(string initialText) { if (ChatMod.Instance != null) ChatMod.Instance.SetOpen(true, initialText); }

        public static void Close() { if (ChatMod.Instance != null) ChatMod.Instance.SetOpen(false, null); }

        /// <summary>Processes a line as if the player typed it.</summary>
        public static void Submit(string text)
        {
            if (text == null) return;
            text = text.Trim();
            if (text.Length == 0) return;

            if (TryRunLocal(text)) return;   // a local command: the adapter never sees it

            var handlers = MessageSubmitted;
            if (handlers != null)
            {
                // one handler throwing must not stop the others
                foreach (Delegate d in handlers.GetInvocationList())
                {
                    try { ((Action<string>)d)(text); }
                    catch (Exception ex) { MelonLogger.Error(ex); }
                }
            }
            else if (MatchPrefix(text) != null && Commands.GetRoot().Children.Count > 0)
            {
                // no adapter to take it, and it looks like a command: say so instead of posting it as chat
                Print(ChatFormat.Colorize("Unknown or incomplete command", ChatFormat.Red));
            }
            else
            {
                Receive(LocalName, text);
            }
        }

        /// <summary>Runs the line if the local tree matches all of it and ends on an executable node.
        /// Returns true when the line was handled here (false = pass it on).</summary>
        static bool TryRunLocal(string text)
        {
            string prefix = MatchPrefix(text);
            if (prefix == null || Commands.GetRoot().Children.Count == 0) return false;

            var source = new ChatSource(LocalName);
            try
            {
                var parse = Commands.Parse(text.Substring(prefix.Length), source);

                // partly matched, failed to parse, or stopped on a node with no Executes: not ours (maybe the server's)
                if (parse.Reader.CanRead() || parse.Exceptions.Count > 0 || parse.Context.Command == null) return false;

                Commands.Execute(parse);
            }
            catch (Exception ex)
            {
                string message = ex is CommandSyntaxException ? ChatMod.CleanError(ex.Message) : ex.Message;
                Print(ChatFormat.Colorize(message, ChatFormat.Red));
                if (!(ex is CommandSyntaxException)) MelonLogger.Error(ex);
                return true;   // it was ours and it failed: don't also send it on
            }

            return !source.Forwarded;
        }

        internal static void RaiseOpenState(bool open)
        {
            if (OpenStateChanged == null) return;
            try { OpenStateChanged(open); }
            catch (Exception ex) { MelonLogger.Error(ex); }
        }
    }
}
