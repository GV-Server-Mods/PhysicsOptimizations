using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using VRage;
using VRage.GameServices;
using VRage.Network;
using VRageMath;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Keen bug fixes ported from DePatch (hub GVK-Settings#774 part 6), checked against SE 1.211 and kept only
    /// where Keen, Performance Improvements, Multigrid Projector and Torch don't already cover them:
    /// 1. Palette guard: refuses a palette change that doesn't carry exactly 14 colours.
    /// 2. Mod update check: a mod whose Workshop copy is newer than the installed one counts as out of date.
    /// 3. Refinery queue trim: a refinery's partial queue removal isn't broadcast; clients only use the
    ///    queue's emptiness, and every rebuild re-sends the whole queue anyway.
    /// Each has its own switch and ignores the plugin master switch, like the conversion-rights fix.
    /// </summary>
    public static class KeenFixes
    {
        private const string LogSource = "KeenFixes";

        private static long _paletteRequestsRefused;
        private static long _staleModsFound;
        private static long _refineryBroadcastsSkipped;

        private static readonly Action<MyProductionBlock, int, MyFixedPoint, float> OnRemoveQueueItem = CreateOnRemoveQueueItem();

        public static long PaletteRequestsRefused => Interlocked.Read(ref _paletteRequestsRefused);
        public static long StaleModsFound => Interlocked.Read(ref _staleModsFound);
        public static long RefineryBroadcastsSkipped => Interlocked.Read(ref _refineryBroadcastsSkipped);

        public static void RegisterPatches(PatchContext ctx)
        {
            Register(ctx, LogSource,
                typeof(MyPlayerCollection).GetMethod("OnPlayerColorsChangedRequest", BindingFlags.Static | BindingFlags.NonPublic, null,
                    new[] { typeof(int), typeof(List<Vector3>) }, null),
                typeof(KeenFixes), nameof(Prefix_OnPlayerColorsChangedRequest), false,
                "MyPlayerCollection.OnPlayerColorsChangedRequest");

            Register(ctx, LogSource,
                typeof(MyWorkshopItem).GetMethod("IsUpToDate", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null),
                typeof(KeenFixes), nameof(Suffix_IsUpToDate), true,
                "MyWorkshopItem.IsUpToDate");

            if (OnRemoveQueueItem == null)
            {
                Log.Warn(LogSource, "Could not bind MyProductionBlock.OnRemoveQueueItem! The refinery queue trim is inactive.");
                return;
            }
            Register(ctx, LogSource,
                typeof(MyProductionBlock).GetMethod("OnRemoveQueueItemRequest", BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new[] { typeof(int), typeof(MyFixedPoint), typeof(float) }, null),
                typeof(KeenFixes), nameof(Prefix_OnRemoveQueueItemRequest), false,
                "MyProductionBlock.OnRemoveQueueItemRequest");
        }

        /// <summary>Adds one prefix or suffix and registers the target with the conflict audit.</summary>
        internal static void Register(PatchContext ctx, string logSource, MethodInfo target, Type patchOwner, string patchName, bool suffix, string label)
        {
            try
            {
                if (target == null)
                {
                    Log.Warn(logSource, $"Could not find {label} to patch! That fix is inactive.");
                    return;
                }

                MethodInfo patch = patchOwner.GetMethod(patchName, BindingFlags.Static | BindingFlags.Public);
                var pattern = ctx.GetPattern(target);
                if (suffix) pattern.Suffixes.Add(patch);
                else pattern.Prefixes.Add(patch);
                PatchConflictAudit.RegisterTarget(target);
                Log.Info(logSource, $"Registered {label} {(suffix ? "Suffix" : "Prefix")} hook.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, logSource, $"Failed to register {label} hook!");
            }
        }

        private static Action<MyProductionBlock, int, MyFixedPoint, float> CreateOnRemoveQueueItem()
        {
            try
            {
                MethodInfo method = typeof(MyProductionBlock).GetMethod("OnRemoveQueueItem", BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new[] { typeof(int), typeof(MyFixedPoint), typeof(float) }, null);
                return method == null
                    ? null
                    : (Action<MyProductionBlock, int, MyFixedPoint, float>)Delegate.CreateDelegate(typeof(Action<MyProductionBlock, int, MyFixedPoint, float>), method);
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to bind MyProductionBlock.OnRemoveQueueItem.");
                return null;
            }
        }

        /// <summary>
        /// Prefix on the server event MyPlayerCollection.OnPlayerColorsChangedRequest. Keen's palette code assumes
        /// 14 slots, but the request handler still stores any count for a player id without a live player
        /// (checked on 1.211). Refuses the request and records a validation failure, as DePatch did.
        /// Keen's ValidationFailed no longer drops the client on 1.211; it only records the failure.
        /// </summary>
        public static bool Prefix_OnPlayerColorsChangedRequest(List<Vector3> newColors)
        {
            var cfg = PhysicsOptimizerPlugin.Instance?.Config;
            if (cfg == null || !cfg.EnableColorPaletteGuard) return true;
            if (MyEventContext.Current.IsLocallyInvoked) return true;
            if (GameFixRules.IsValidPalette(newColors?.Count)) return true;

            Interlocked.Increment(ref _paletteRequestsRefused);
            ulong sender = MyEventContext.Current.Sender.Value;
            string name = MySession.Static?.Players?.TryGetIdentityNameFromSteamId(sender) ?? "unknown";
            Log.Warn(LogSource, $"Refused a palette change with {(newColors == null ? "no" : newColors.Count.ToString())} colours (needs {GameFixRules.PaletteSlotCount}) from {name} ({sender}).");

            if (MyMultiplayer.Static is MyMultiplayerServerBase server)
            {
                server.ValidationFailed(sender, true, "Palette change without 14 colours", false);
            }
            else
            {
                MyEventContext.ValidationFailed();
            }
            return false;
        }

        /// <summary>
        /// Suffix on MyWorkshopItem.IsUpToDate. For non-legacy items Keen trusts Steam's NeedsUpdate flag alone,
        /// which can miss an update at server start; Keen's legacy-item path already compares the timestamps.
        /// Runs only while mods are checked at world load.
        /// </summary>
        public static void Suffix_IsUpToDate(MyWorkshopItem __instance, ref bool __result)
        {
            if (!__result || __instance == null) return;
            var cfg = PhysicsOptimizerPlugin.Instance?.Config;
            if (cfg == null || !cfg.EnableModUpdateCheckFix) return;
            if (!GameFixRules.IsWorkshopItemStale(__instance.TimeUpdated, __instance.LocalTimeUpdated)) return;

            __result = false;
            Interlocked.Increment(ref _staleModsFound);
            Log.Info(LogSource, $"Mod {__instance.Id} '{__instance.Title}' is newer on the Workshop than the installed copy; marking it out of date so it downloads.");
        }

        /// <summary>
        /// Prefix on the server event MyProductionBlock.OnRemoveQueueItemRequest, for refineries. A partial removal is
        /// applied on the server only, without the broadcast to clients. The removal that empties an entry goes out as
        /// "drop the whole entry", because the clients' entry still holds what they were never told about.
        /// Not on RemoveFirstQueueItemAnnounce: the runtime inlines it into MyRefinery, so a patch there never runs.
        /// </summary>
        public static bool Prefix_OnRemoveQueueItemRequest(MyProductionBlock __instance, int idx, ref MyFixedPoint amount, float progress)
        {
            if (!(__instance is MyRefinery) || !Sync.IsServer || idx != 0) return true;
            var cfg = PhysicsOptimizerPlugin.Instance?.Config;
            if (cfg == null || !cfg.EnableRefineryQueueTrim) return true;
            if (__instance.IsQueueEmpty) return true;

            switch (GameFixRules.GetRefineryRemoval(amount.RawValue, __instance.GetQueueItem(0).Amount.RawValue))
            {
                case QueueRemoval.ServerOnly:
                    OnRemoveQueueItem(__instance, 0, amount, progress);
                    Interlocked.Increment(ref _refineryBroadcastsSkipped);
                    return false;
                case QueueRemoval.WholeEntry:
                    amount = -1;
                    return true;
                default:
                    return true;
            }
        }
    }
}
