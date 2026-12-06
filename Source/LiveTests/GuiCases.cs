using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace Multiplayer.LiveTests;

// Input that only exists while something is drawn. Compat often syncs a field by watching it around a gizmo's or a
// window's OnGUI: its prefix starts watching, the UI changes the field, its postfix sends the change. A request here
// runs in a real OnGUI event and changes the field in a postfix that runs before every other postfix, where a slider
// or list click would have changed it, so compat's own prefix and postfix do the rest.
public static partial class Actions
{
    private static readonly Harmony GuiHarmony = new("rwmt.live-tests.gui");
    private static readonly HashSet<MethodBase> GuiPatched = new();
    private static readonly Queue<JsonElement> GuiRequests = new();
    private static bool guiHooked;
    private static int guiEvents;
    private static GuiChange pendingChange;

    // How many OnGUI events a window has to draw once after a request.
    private const int GuiFrames = 120;

    private sealed class GuiChange
    {
        public object Drawn, Owner;
        public string Path, Target;
        public JsonElement Value;
        public int FramesLeft = GuiFrames;
    }

    /// <summary>
    /// Changes a field while a gizmo or window draws: "target" is "gizmo" (a named "thing", and the "gizmo" type or
    /// the "label_key" of its button) or "window" (the "window" type, open on this peer). "on" is the field's owner: "thing", "comp:Type" or
    /// "window"; "field" a dotted path; "value" a bool, number, def name or string.
    /// </summary>
    [DebugAction(Category, "Live: gui", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Gui()
    {
        Require(!MP.ExecutingCmds, "Change from the interface, like a player");
        Require(pendingChange == null && GuiRequests.Count == 0, "A gui request is still pending");
        if (!guiHooked)
        {
            GuiHarmony.Patch(AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI)),
                postfix: new HarmonyMethod(typeof(Actions), nameof(DrainGui)));
            guiHooked = true;
        }
        guiEvents = 0;
        GuiRequests.Enqueue(Request());
    }

    /// <summary>
    /// Whether OnGUI ran since the last gui request. On RimWorld 1.7's engine a covered or hidden game window gets no
    /// OnGUI, so a request waits until the window is shown.
    /// </summary>
    [DebugAction(Category, "Live: gui status", allowedGameStates = AllowedGameStates.Invalid)]
    public static void GuiStatus() =>
        Emit("gui_status", new { queued = GuiRequests.Count, pending = pendingChange?.Target, events = guiEvents });

    private static void DrainGui()
    {
        guiEvents++;
        try
        {
            if (GuiRequests.Count > 0) StartGui(GuiRequests.Dequeue());
            if (pendingChange != null && --pendingChange.FramesLeft <= 0)
            {
                var target = pendingChange.Target;
                pendingChange = null;
                throw new InvalidOperationException($"{target} was not drawn within {GuiFrames} OnGUI events");
            }
        }
        catch (Exception e)
        {
            pendingChange = null;
            Log.Error("[MP-LIVE] gui request failed: " + e.Message);
        }
    }

    private static void StartGui(JsonElement request)
    {
        Require(Event.current != null, "Not in an OnGUI event");
        var change = new GuiChange { Path = Str(request, "field"), Value = request.GetProperty("value") };
        Require(change.Path != null, "No field to change");
        MethodBase drawMethod;
        if (Str(request, "target") == "window")
        {
            var type = GenTypes.GetTypeInAnyAssembly(Str(request, "window"));
            var window = Find.WindowStack.Windows.FirstOrDefault(w => w.GetType() == type);
            Require(window != null, $"No {Str(request, "window")} window is open");
            change.Drawn = window;
            change.Target = type.Name;
            drawMethod = AccessTools.Method(type, nameof(Window.DoWindowContents));
        }
        else
        {
            var thing = NamedThing(Str(request, "thing"));
            Require(thing is { Spawned: true }, $"{Str(request, "thing")} is not spawned");
            var gizmo = FindGizmo(thing, Str(request, "gizmo"), Str(request, "label_key"));
            change.Drawn = gizmo;
            change.Target = $"{gizmo.GetType().Name} of {Str(request, "thing")}";
            drawMethod = AccessTools.Method(gizmo.GetType(), nameof(Gizmo.GizmoOnGUI),
                [typeof(Vector2), typeof(float), typeof(GizmoRenderParms)]);
        }
        change.Owner = Str(request, "on") switch
        {
            "window" or "thing" or null => change.Drawn is Window ? change.Drawn : NamedThing(Str(request, "thing")),
            var on when on.StartsWith("comp:") => (NamedThing(Str(request, "thing")) as ThingWithComps)?.AllComps
                .FirstOrDefault(c => c.GetType().FullName == on.Substring(5))
                ?? throw new InvalidOperationException($"{Str(request, "thing")} has no {on.Substring(5)}"),
            var on => throw new InvalidOperationException("Unknown owner " + on),
        };
        PatchDraw(drawMethod);
        pendingChange = change;
        // A window is drawn by the window stack; a gizmo only by the inspect pane, which may be closed, so draw it here.
        if (change.Drawn is Gizmo drawn)
        {
            drawn.GizmoOnGUI(new Vector2(UI.screenWidth / 2f, UI.screenHeight / 2f), 400f, new GizmoRenderParms());
            Require(pendingChange == null, $"{change.Target} drew without reaching its postfix");
        }
    }

    private static void PatchDraw(MethodBase method)
    {
        if (GuiPatched.Add(method))
            GuiHarmony.Patch(method, postfix: new HarmonyMethod(typeof(Actions), nameof(GuiPostfix)) { priority = Priority.First });
        // Ours must run first: compat's postfix ends the watch, and a change after it would not be sent.
        var postfixes = Harmony.GetPatchInfo(method).Postfixes;
        var ours = postfixes.First(p => p.owner == GuiHarmony.Id);
        var earlier = postfixes.Where(p => p != ours && (p.priority > ours.priority || p.priority == ours.priority && p.index < ours.index)).ToList();
        Require(earlier.Count == 0, $"{method.DeclaringType.Name}.{method.Name} has postfixes that run before the change: "
            + string.Join(", ", earlier.Select(p => p.owner)));
    }

    private static void GuiPostfix(object __instance)
    {
        var change = pendingChange;
        if (change == null || !ReferenceEquals(__instance, change.Drawn)) return;
        pendingChange = null;
        var before = SetPath(change.Owner, change.Path.Split('.'), 0, change.Value, out var after);
        Emit("gui_set", new { target = change.Target, field = change.Path, before = Show(before), after = Show(after) });
    }

    // Sets owner.a.b.c, writing structs back up the path. Returns the old value.
    private static object SetPath(object owner, string[] path, int index, JsonElement value, out object after)
    {
        var field = AccessTools.Field(owner.GetType(), path[index]);
        Require(field != null, $"{owner.GetType().Name} has no field {path[index]}");
        if (index == path.Length - 1)
        {
            var before = field.GetValue(owner);
            after = ConvertValue(value, field.FieldType);
            field.SetValue(owner, after);
            return before;
        }
        var child = field.GetValue(owner);
        Require(child != null, $"{owner.GetType().Name}.{path[index]} is null");
        var old = SetPath(child, path, index + 1, value, out after);
        // A struct was changed as a boxed copy.
        if (field.FieldType.IsValueType) field.SetValue(owner, child);
        return old;
    }

    private static object ConvertValue(JsonElement value, Type type) => value.ValueKind switch
    {
        // [r, g, b, a]
        JsonValueKind.Array when type == typeof(Color) =>
            new Color(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle(), value[3].GetSingle()),
        JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        JsonValueKind.Number when type == typeof(float) => value.GetSingle(),
        JsonValueKind.Number when type == typeof(double) => value.GetDouble(),
        JsonValueKind.Number => value.GetInt32(),
        _ when typeof(Def).IsAssignableFrom(type) => GenDefDatabase.GetDef(type, value.GetString()),
        _ => value.GetString(),
    };

    private static string Show(object value) => value is Def def ? def.defName : value?.ToString();

    /// <summary>A gizmo of the thing, by type name, or a button by the translation of its label key.</summary>
    private static Gizmo FindGizmo(Thing thing, string type, string labelKey)
    {
        // Selected, as when a player clicks it: some mods act on the selection rather than on the thing.
        Find.Selector.ClearSelection();
        Find.Selector.Select(thing, playSound: false, forceDesignatorDeselect: false);
        var gizmos = thing.GetGizmos().ToList();
        if (type != null)
        {
            var byType = gizmos.FirstOrDefault(g => g.GetType().FullName == type);
            Require(byType != null, $"{thing.def.defName} has no {type}; it has: {string.Join(", ", gizmos.Select(g => g.GetType().Name))}");
            return byType;
        }
        var label = labelKey.Translate().ToString();
        // A label with an argument, such as a percentage, matches on its text before the argument.
        var argument = label.IndexOf("{0}", StringComparison.Ordinal);
        var command = gizmos.OfType<Command>().FirstOrDefault(c => argument < 0 ? c.Label == label : c.Label.StartsWith(label.Substring(0, argument)));
        Require(command != null, $"{thing.def.defName} has no button labelled \"{label}\"; it has: "
            + string.Join(", ", gizmos.OfType<Command>().Select(c => c.Label)));
        return command;
    }
}
