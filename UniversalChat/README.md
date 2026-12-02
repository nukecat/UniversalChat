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
2. `dotnet build -c Release` for a Mono game (`net472`), or `dotnet build -c Release -p:TargetFramework=net6.0`
   for an IL2CPP game.
3. Drop `UniversalChat.dll` into `<Game>/Mods` and `Brigadier.NET.dll` (from the build output) into `<Game>/UserLibs`.

Adapters: put the game's `Assembly-CSharp.dll` into `ExampleAdapter/libs/`; everything else is resolved automatically
(UniversalChat is a project reference, so no DLL path to set).

## Make an adapter for a game
See `ExampleAdapter/ChatAdapter.cs`. Reference `UniversalChat.dll`, then:

| You want to...            | Use                                              |
|---------------------------|--------------------------------------------------|
| show an incoming message  | `ChatAPI.Receive(name, msg)` / `ChatAPI.Print(richText)` |
| send what the player types| `ChatAPI.MessageSubmitted += text => ...`        |
| block game controls       | Harmony prefix returning `!ChatAPI.IsOpen`       |
| restrict when chat opens  | `ChatAPI.CanOpen = () => ...`                    |
| show commands in suggestions | `ChatAPI.Dispatcher.Register(l => l.Literal("tp").Then(a => a.Argument("x", Arguments.Float())))` (shape only, the chat never runs it) |
| use several trees (local + server, swappable) | `ChatAPI.AddTree(tree)` / `ChatAPI.RemoveTree(tree)` |
| where command text starts | `ChatAPI.CommandPrefix = "/"` (default, suggestions only) |
| change line layout        | `ChatAPI.MessageFormat = "<color=#AAAAAA>{0}:</color> {1}"` |

`ChatSource` (`c.Source.Reply(richText)`, `c.Source.Error(text)`) is a handy source type if you execute
Brigadier commands yourself.

**The chat never runs or checks commands.** Every submitted line reaches `MessageSubmitted` untouched, and the adapter
decides what it is: normal chat, a server command, or a local command it executes itself (the example adapter runs its
own Brigadier dispatcher for that). Command trees (`ChatAPI.Dispatcher` plus any added with `ChatAPI.AddTree`) are used
only for suggestions, so nothing in them needs `Executes` and a wrong or missing node never blocks a line.

Suggestions start after `CommandPrefix` (default `/`) and merge all trees into one list: commands, the branches that
can follow (`tp  <x> <y>`), and argument placeholders. `Up`/`Down` move the highlighted entry, `Tab` accepts it and the
box then shows the next level. Without suggestions, `Up`/`Down` browse your input history. Earlier trees win on name
clashes.

With no adapter at all, typed messages are simply echoed locally.

## Config (`UserData/MelonPreferences.cfg`, category `UniversalChat`)
OpenKey, PlayerName, FontSize, Scale, WidthPercent, BackgroundOpacity, FadeDelaySeconds,
VisibleLinesClosed/Open, MaxHistory, UnlockCursorWhileOpen, AllowRichTextInput, Renderer (`UGUI` default, or `IMGUI`), DebugInput (logs every key event to the console).

Player-typed rich text is stripped by default (so nobody can spam giant `<size>` text);
set `AllowRichTextInput = true` to allow it.

## Renderers
- **UGUI (default):** a screen-space canvas with legacy `UnityEngine.UI.Text`, per-line backgrounds, drop shadows and
  automatic wrapping. No IMGUI drawing calls and no TextMeshPro needed. Typing still comes from IMGUI key events.
- **IMGUI:** the original renderer. If uGUI fails to initialise (missing font, stripped UI classes, interop errors) the
  mod logs `uGUI renderer failed, falling back to IMGUI: ...` once and switches automatically.
