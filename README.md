# UniversalChat (MelonLoader 0.6+)

Minimal Minecraft-style chat overlay: semi-transparent line backgrounds, drop shadow,
fade-out when idle, scrollable history, input history (Up/Down), and command suggestions with Tab completion from
[Brigadier.NET](https://github.com/AtomicBlom/Brigadier.NET) command trees.
Text uses **Unity rich text**: `<b>`, `<i>`, `<color=#FF5555>`, `<size=20>`.

## Build
No game install or game path needed. References come from NuGet (MelonLoader/Harmony, `UnityEngine.Modules`,
Brigadier.NET) plus an optional `libs/` folder.

1. Get `UnityEngine.UI.dll` into `UniversalChat/libs/` (one file, only needed to compile). Any of these works:
   - from any Unity game's `<Game>_Data/Managed/` folder (it is the same file; version does not matter much),
   - from a Unity Editor install: `Editor/Data/UnityExtensions/Unity/GUISystem/UnityEngine.UI.dll` (2018 and older),
   - from any Unity project you have built: `Library/ScriptAssemblies/UnityEngine.UI.dll`.
2. *(Optional, TextMeshPro)* The TMP DLL differs per runtime, so each has its own folder (create it):
   - **Mono** (`net472`): `UniversalChat/libs/mono/` <- the game's `<Game>_Data/Managed/Unity.TextMeshPro.dll`.
   - **IL2CPP** (`net6.0`): `UniversalChat/libs/il2cpp/` <- the DLL MelonLoader generated, found in
     `<Game>/MelonLoader/Il2CppAssemblies/` (the file name contains `TextMeshPro`; its namespace is `Il2CppTMPro`).
     If the compiler complains about missing base types, copy `Il2CppInterop.Runtime.dll`
     (`<Game>/MelonLoader/net6/`) and `Il2Cppmscorlib.dll` (`Il2CppAssemblies/`) into the same folder.

   When a `*TextMeshPro*.dll` is found for the target, the build defines `TMP` and the chat can render with
   TextMeshPro; otherwise it uses legacy Text. Do not put these DLLs directly in `libs/`.
3. `dotnet build -c Release` for a Mono game (`net472`), or `dotnet build -c Release -p:TargetFramework=net6.0`
   for an IL2CPP game.
4. Drop `UniversalChat.dll` into `<Game>/Mods` and `Brigadier.NET.dll` (from the build output) into `<Game>/UserLibs`.

Adapters: put the game's `Assembly-CSharp.dll` into `ExampleAdapter/libs/`; everything else is resolved automatically
(UniversalChat is a project reference, so no DLL path to set).

## Make an adapter for a game
See `ExampleAdapter/ChatAdapter.cs`. Reference `UniversalChat.dll`, then:

| You want to...            | Use                                              |
|---------------------------|--------------------------------------------------|
| show an incoming message  | `ChatAPI.Receive(name, msg)` / `ChatAPI.Print(richText)` |
| send what the player types| `ChatAPI.MessageSubmitted += text => ...`        |
| open the chat             | `ChatAPI.Open()` / `ChatAPI.Open("/")` from whatever key, button or event you like. The chat has **no open key** of its own |
| block game controls       | automatic for the legacy `Input` class (see below); for other input systems a Harmony prefix returning `!ChatAPI.InputBlocked` |
| restrict when chat opens  | `ChatAPI.CanOpen = () => ...` (applies to every `Open()`) |
| add a local command (any mod, no adapter needed) | `ChatAPI.Commands.Register(l => l.Literal("heal").Executes(c => { c.Source.Reply("ok"); return 1; }))` |
| show commands in suggestions | `ChatAPI.Dispatcher.Register(l => l.Literal("tp").Then(a => a.Argument("x", Arguments.Float())))` (shape only, the chat never runs it) |
| use several trees (local + server, swappable) | `ChatAPI.AddTree(tree)` / `ChatAPI.RemoveTree(tree)` |
| where command text starts | `ChatAPI.CommandPrefix = "/"` (default, suggestions only) |
| change line layout        | `ChatAPI.MessageFormat = "<color=#AAAAAA>{0}:</color> {1}"` |
| turn syntax errors off / stop "Unknown command" | `ChatAPI.ShowSyntaxErrors = false` / `ChatAPI.ShowUnknownCommandErrors = false` |

`ChatSource` (`c.Source.Reply(richText)`, `c.Source.Error(text)`) is a handy source type if you execute
Brigadier commands yourself.

**Local commands.** `ChatAPI.Commands` is the one tree the chat itself *runs*, so any mod can add commands with only
UniversalChat (and Brigadier.NET) as a dependency, with no adapter and no game code (add
`[assembly: MelonAdditionalDependencies("UniversalChat")]` for load order). It is a single shared Brigadier tree, so
registering under an existing literal merges: a second mod can add a subcommand to another mod's `/foo`.

A line runs locally only if `Commands` matches **all** of it and ends on a node with `Executes`. Everything else goes on
to `MessageSubmitted` untouched, so one command can have local and server branches (local `/foo bar`, server
`/foo baz`; suggestions show both). If both sides define exactly the same path, the local one wins. Inside a handler,
`c.Source.Forward()` hands the line to the adapter after all. A failing command prints a red error and is not forwarded.
With no adapter at all, an unmatched `/...` line prints "Unknown or incomplete command" instead of being posted as chat.

**Everything else is not checked.** Other lines reach `MessageSubmitted` untouched, and the adapter decides what they
are. The remaining trees (`ChatAPI.Dispatcher`, plus any added with `ChatAPI.AddTree`) are used only for suggestions and
errors, so nothing in them needs `Executes` and a wrong or missing node never blocks a line.

Suggestions start after `CommandPrefix` (default `/`) and merge all trees into one list: commands, the branches that
can follow (`tp  <x> <y>`), and argument placeholders. `Up`/`Down` move the highlighted entry, `Tab` accepts it and the
box then shows the next level. Without suggestions (or while you are browsing history), `Up`/`Down` browse your input history. Earlier trees win on name
clashes. The box lines up with the word being completed (it moves along as you type or the input scrolls) and stays
inside the chat.

**Syntax errors.** The same box shows one red error instead of suggestions when there is nothing left to suggest
(suggestions always win, the two are never shown together). Like Minecraft, it only parses, never runs anything, and
the line is still sent:

| Input (tree has `tp <x> <y>`) | Box |
|---|---|
| `/tp a`      | `Expected float` (the parser's own message), at `a` |
| `/tp 1 2 3`  | `Unexpected argument '3'` |
| `/gamemode xyz` (only literals allowed) | `Unknown argument 'xyz'` |
| `/foo`       | `Unknown command 'foo'` |

A line is only an error if **no** tree accepts it. An unfinished command (`/tp 1`) is not an error: the grey hint row
(`<y>`) already says what comes next. If your trees describe only some of the game's commands, set
`ChatAPI.ShowUnknownCommandErrors = false` so the others are not flagged; mistakes inside commands that *are* in a
tree are still reported. `ShowSyntaxErrors = false` (or the config entry) turns it all off.

With no adapter at all, typed messages are simply echoed locally.

## Config (`UserData/MelonPreferences.cfg`, category `UniversalChat`)
PlayerName, FontSize, Scale, BackgroundOpacity, FadeDelaySeconds,
VisibleLinesClosed/Open, MaxHistory, TextShadow (`AUTO` / `OFF`), UnlockCursorWhileOpen, BlockGameInput, AllowRichTextInput, ShowSyntaxErrors,
Renderer (`UGUI` default, or `IMGUI`), TextEngine (`AUTO` default or `LEGACY`), DebugInput (logs every key event to the console).

Placement (everything is measured in chat pixels, so it follows `Scale`):

| Entry | Default | Meaning |
|---|---|---|
| `WidthPercent` | `0.4` | width of the message list, fraction of the screen (min 160 px, max: whatever fits on screen) |
| `InputWidthPercent` | `0` | width of the input bar, same units; `0` = same as `WidthPercent` |
| `Side` | `LEFT` | `LEFT` or `RIGHT`: which screen edge messages, input and suggestions stick to |
| `OffsetX` | `8` | gap to that edge |
| `OffsetY` | `8` | gap to the bottom of the screen (how high the whole chat stands) |
| `Padding` | `0` | extra space on every border: added to both offsets, and the chat also stays this far from the opposite edge |

When the input is wider or narrower than the messages, both are flush with the chosen side.

Player-typed rich text is stripped by default (every `<tag>`, including TextMeshPro's, so nobody can spam giant
text or inject sprites); set `AllowRichTextInput = true` to allow it.

## Opening the chat
There is no open key in UniversalChat: the adapter decides, usually in `OnUpdate`
(`if (Input.GetKeyDown(KeyCode.T)) ChatAPI.Open();`, see `ExampleAdapter`). `ChatAPI.Open("/")` opens with text already
typed. The character that the opening key press produces is swallowed for you, and so is an Enter / Escape press that
opened it, so any key works. Inside the chat, Enter sends and Escape closes.

## Input blocking
While the chat is open (`ChatAPI.BlockGameInput`, config `BlockGameInput`, default on) the game gets no input:

- every legacy `UnityEngine.Input` query (`GetKey*`, `GetButton*`, `GetAxis*`, `GetMouseButton*`, `anyKey`,
  `inputString`, `mouseScrollDelta`, `touchCount`) is patched with Harmony to answer "nothing"; `mousePosition` still
  works so the game's UI can hover,
- IMGUI key, mouse and scroll events are consumed so other `OnGUI` code never sees them,
- `EventSystem.sendNavigationEvents` is switched off, so arrows / Enter cannot move or press the game's own uGUI buttons.

The chat reads its own keys from IMGUI events, so it is not affected. **Not covered:** the new Input System, Rewired and
similar; patch those with `ChatAPI.InputBlocked`. On IL2CPP the `Input` patch detours the native method, which only
works where the game did not inline the call. If a patch fails, the log says so and the chat still works.

## Editing
The input bar behaves like a normal text field: `Left`/`Right`/`Home`/`End` (hold `Shift` to select, `Ctrl` to jump by
word), `Backspace`/`Delete` (`Ctrl` deletes a word), `Ctrl+A` select all, `Ctrl+C` / `Ctrl+X` / `Ctrl+V` (also
`Ctrl+Insert` / `Shift+Insert`), `PageUp`/`PageDown` scroll the history. With the mouse: click to place the caret,
drag to select, double click selects a word, triple click everything. `Up`/`Down` browse what you sent before (your
unsent text comes back at the end), or move through suggestions when there are any.

## Renderers and text engines
- **UGUI (default):** screen-space canvas with per-line backgrounds, shadows and wrapping. Typing still comes from
  IMGUI key events. Text is rendered with **TextMeshPro** when the build has TMP support, the game ships TMP with a
  default font asset, and `TextEngine = AUTO`; otherwise with legacy `UnityEngine.UI.Text`. The log says which one
  was picked (`uGUI text engine: ...`). TextMeshPro has no UI `Shadow`, so each line gets a dark offset copy instead.
- **IMGUI:** the original renderer, used automatically if uGUI fails to initialise.
- Both rich text dialects accept `<b>`, `<i>`, `<color=#RRGGBB>`, `<size=N>`. TextMeshPro additionally understands
  its own tags (`<sprite=..>`, `<mark>`, ...) in lines you print from an adapter.

## Fonts and icons
The adapter chooses what the chat is drawn with, normally the **game's own** assets, through `ChatAPI`:

| Property | Type | Used by |
|---|---|---|
| `ChatAPI.TmpFont` | a `TMP_FontAsset` (as `object`) | TextMeshPro engine; `null` = TMP default |
| `ChatAPI.TmpSpriteAsset` | a `TMP_SpriteAsset` (as `object`) | TextMeshPro engine; where `<sprite>` tags are looked up |
| `ChatAPI.Font` | a `UnityEngine.Font` | legacy Text engine; `null` = built-in |

They can be changed at any time (for example after a scene loads) and apply to everything already on screen.
`TmpFont`/`TmpSpriteAsset` are typed `object` so an adapter does not need its own TextMeshPro reference to hand them over;
anything that is not the right type is ignored. The IMGUI fallback ignores all three.

**Icons** are TextMeshPro sprite tags inside the text: `ChatAPI.Print("<sprite name=\"coin\"> 5 coins")` or
`<sprite=3>`, looked up in `TmpSpriteAsset` (or TMP's default sprite asset). The drop shadow keeps the icon's space but
draws it fully transparent, so there is no doubled icon. With legacy Text or IMGUI the tags are removed instead of
showing up as raw text.
