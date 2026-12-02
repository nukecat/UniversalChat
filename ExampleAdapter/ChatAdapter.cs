using Brigadier.NET;
using Brigadier.NET.Exceptions;
using HarmonyLib;
using MelonLoader;
using UniversalChat;

[assembly: MelonInfo(typeof(ChatAdapterExample.Adapter), "MyGame Chat Adapter", "1.0.0", "YourName")]
[assembly: MelonGame("StudioName", "GameName")]                 // limit to the target game
[assembly: MelonAdditionalDependencies("UniversalChat")]         // make sure the base loads first

namespace ChatAdapterExample
{
    /// <summary>
    /// The chat only does UI: it hands you every line as text (MessageSubmitted) and uses command trees
    /// purely for SUGGESTIONS. It never runs or validates a command. You decide what each line means.
    ///   1. OUTGOING:    MessageSubmitted -> chat, server command or local command, your call.
    ///   2. INCOMING:    when the game receives a chat message, call ChatAPI.Receive.
    ///   3. INPUT:       stop the game from reacting to keys while the chat is open.
    ///   4. SUGGESTIONS: describe your commands in a tree (ChatAPI.Dispatcher / AddTree).
    /// </summary>
    public class Adapter : MelonMod
    {
        // Our own client-side commands: used for suggestions AND executed by us below.
        readonly CommandDispatcher<ChatSource> local = new CommandDispatcher<ChatSource>();

        public override void OnInitializeMelon()
        {
            // 1. every submitted line arrives here, untouched
            ChatAPI.MessageSubmitted += OnSubmitted;

            // 4a. server commands: only their SHAPE, for suggestions (the chat never runs this tree)
            ChatAPI.Dispatcher.Register(l => l.Literal("kick")
                .Then(a => a.Argument("player", Arguments.Word())));

            // 4b. local commands: registered with Executes, shown in suggestions via AddTree
            local.Register(l => l.Literal("heal")
                .Executes(c =>
                {
                    // Player.Local.Heal();
                    c.Source.Reply(ChatFormat.Colorize("Healed!", ChatFormat.Green));
                    return 1;
                }));

            local.Register(l => l.Literal("tp")
                .Then(a => a.Argument("x", Arguments.Float())
                    .Then(b => b.Argument("y", Arguments.Float())
                        .Executes(c =>
                        {
                            float x = Arguments.GetFloat(c, "x");
                            float y = Arguments.GetFloat(c, "y");
                            // Player.Local.Teleport(x, y);
                            c.Source.Reply("Teleported to " + x + ", " + y);
                            return 1;
                        }))));
            ChatAPI.AddTree(local);

            // optional: fonts and icons from the GAME's own assets (TextMeshPro engine, see README "Fonts and icons").
            // Grab them however the game exposes them, e.g. from one of its existing TMP texts or by name:
            //   foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())   MelonLogger.Msg("font: " + f.name);
            //   foreach (var a in Resources.FindObjectsOfTypeAll<TMP_SpriteAsset>()) MelonLogger.Msg("icons: " + a.name);
            // ChatAPI.TmpFont        = theGameFontAsset;     // TMP_FontAsset, null = default
            // ChatAPI.TmpSpriteAsset = theGameIconAsset;     // TMP_SpriteAsset, null = default
            // ChatAPI.Print("<sprite name=\"coin\"> picked up 5 coins");   // icons are just tags in the text
            // Legacy Text engine instead: ChatAPI.Font = someUnityFont;  (no icons there)

            // optional: these trees only describe SOME commands, so don't mark the others as "Unknown command".
            // (errors inside kick / heal / tp, e.g. "/tp abc", are still shown)
            // ChatAPI.ShowUnknownCommandErrors = false;

            // optional: where command text starts (suggestions only), default "/"
            // ChatAPI.CommandPrefix = "/";

            // optional: only allow chat in gameplay
            // ChatAPI.CanOpen = () => GameManager.Instance != null && GameManager.Instance.InMatch;

            ChatAPI.Info("Chat adapter loaded. Press T to chat, Tab completes commands.");
        }

        void OnSubmitted(string text)
        {
            // just check how it looks, don't ask whether the command exists
            if (text.StartsWith("/"))
            {
                string command = text.Substring(1);

                // run it ourselves if it is one of our local commands
                var source = new ChatSource("Me");
                var parse = local.Parse(command, source);
                if (parse.Context.Nodes.Count > 0)
                {
                    try { local.Execute(parse); }
                    catch (CommandSyntaxException ex) { source.Error(ex.Message.Replace("<--[HERE]", " [HERE]")); }
                    return;
                }

                // MyGameNetwork.SendCommand(command);        // <- the server executes it
                return;
            }

            // MyGameNetwork.SendChat(text);                  // <- game-specific
            ChatAPI.Receive("Me", text);                      // remove if the server echoes it back
        }
    }

    // 2. incoming: patch whatever method the game calls when a chat message arrives
    // [HarmonyPatch(typeof(ChatManager), "OnMessageReceived")]
    // static class IncomingPatch
    // {
    //     static void Postfix(string playerName, string message) => ChatAPI.Receive(playerName, message);
    // }

    // 3. input: skip the game's player controls while typing
    // [HarmonyPatch(typeof(PlayerController), "Update")]
    // static class BlockInputPatch
    // {
    //     static bool Prefix() => !ChatAPI.IsOpen;   // false = skip original
    // }
}
