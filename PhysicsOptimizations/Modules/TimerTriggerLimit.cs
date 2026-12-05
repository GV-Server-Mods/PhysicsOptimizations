using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Sandbox;
using SpaceEngineers.Game.Entities.Blocks;
using Torch.Managers.PatchManager;
using VRage.Network;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Trigger Now limit (hub GVK-Settings#774 part 8): a timer accepts at most one Trigger Now every
    /// TimerTriggerMinIntervalTicks (10) ticks, from any source; extra triggers in that window are dropped.
    /// Countdowns never pass through here (a finished countdown fires from UpdateAfterSimulation10).
    ///
    /// Every server-side source (buttons, sensors, event controllers, other timers, programmable blocks, mods)
    /// calls MyTimerBlock.OnTrigger, which raises the Trigger event. On the server, raising an event sends it to
    /// clients first and only then runs it locally (MyReplicationLayer.DispatchEvent), so the limit sits on
    /// OnTrigger: a dropped trigger is never broadcast. A Trigger Now from a client's terminal reaches the server
    /// as the event itself; refusing it there with ValidationFailed also stops the server re-broadcasting it.
    /// </summary>
    public static class TimerTriggerLimit
    {
        private const string LogSource = "TimerTriggerLimit";

        private sealed class TriggerRecord
        {
            public ulong LastFrame;
            public bool HasAccepted;
        }

        private static readonly ConditionalWeakTable<MyTimerBlock, TriggerRecord> Records = new();
        private static readonly ConditionalWeakTable<MyTimerBlock, TriggerRecord>.CreateValueCallback NewRecord = _ => new TriggerRecord();

        // Set by the OnTrigger prefix for the one Trigger event it lets through, so the event's local run isn't counted twice.
        [ThreadStatic] private static MyTimerBlock _approved;

        private static long _triggersDropped;

        public static long TriggersDropped => Interlocked.Read(ref _triggersDropped);

        public static void RegisterPatches(PatchContext ctx)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            KeenFixes.Register(ctx, LogSource,
                typeof(MyTimerBlock).GetMethod("OnTrigger", flags, null, Type.EmptyTypes, null),
                typeof(TimerTriggerLimit), nameof(Prefix_OnTrigger), false,
                "MyTimerBlock.OnTrigger");

            KeenFixes.Register(ctx, LogSource,
                typeof(MyTimerBlock).GetMethod("Trigger", flags, null, Type.EmptyTypes, null),
                typeof(TimerTriggerLimit), nameof(Prefix_Trigger), false,
                "MyTimerBlock.Trigger");
        }

        /// <summary>Prefix on MyTimerBlock.OnTrigger: drops the request before the Trigger event is raised.</summary>
        public static bool Prefix_OnTrigger(MyTimerBlock __instance)
        {
            _approved = null;
            if (!IsActive(out int interval) || __instance == null || !__instance.IsWorking) return true;
            if (!TryAccept(__instance, interval)) return false;

            _approved = __instance;
            return true;
        }

        /// <summary>
        /// Prefix on the Trigger event handler. Lets through the run OnTrigger approved; limits client requests;
        /// and limits any local run that skipped OnTrigger (for example if the JIT inlined OnTrigger into a caller).
        /// </summary>
        public static bool Prefix_Trigger(MyTimerBlock __instance)
        {
            if (!IsActive(out int interval) || __instance == null)
            {
                _approved = null;
                return true;
            }

            if (MyEventContext.Current.IsLocallyInvoked)
            {
                if (ReferenceEquals(_approved, __instance))
                {
                    _approved = null;
                    return true;
                }
                return TryAccept(__instance, interval);
            }

            if (!__instance.IsWorking || TryAccept(__instance, interval)) return true;
            MyEventContext.ValidationFailed();
            return false;
        }

        private static bool IsActive(out int interval)
        {
            var cfg = PhysicsOptimizerPlugin.Instance?.Config;
            interval = cfg?.TimerTriggerMinIntervalTicks ?? 0;
            return cfg != null && cfg.EnableTimerTriggerLimit && MySandboxGame.Static != null;
        }

        private static bool TryAccept(MyTimerBlock timer, int interval)
        {
            ulong frame = MySandboxGame.Static.SimulationFrameCounter;
            TriggerRecord record = Records.GetValue(timer, NewRecord);
            if (!GameFixRules.IsTriggerAllowed(frame, record.LastFrame, record.HasAccepted, interval))
            {
                Interlocked.Increment(ref _triggersDropped);
                return false;
            }

            record.LastFrame = frame;
            record.HasAccepted = true;
            return true;
        }
    }
}
