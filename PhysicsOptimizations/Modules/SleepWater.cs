using System;
using System.Reflection;
using PhysicsOptimizer.Utils;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game.Components;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Whether Water Mod has part of a grid under water, from the share its grid component keeps (PercentUnderwater).
    /// Looks the mod up once per world and changes nothing in it. Game thread.
    /// </summary>
    internal static class SleepWater
    {
        private const string LogSource = "RigidBodySleep";
        private static bool _looked;
        private static Type _gridClass;
        private static FieldInfo _share;
        private static bool _unreadable;

        public static bool IsAfloat(MyCubeGrid grid)
        {
            if (!_looked) Look();
            if (_unreadable) return true;
            if (_share == null) return false;
            try
            {
                if (!grid.Components.TryGet(_gridClass, out MyComponentBase component) || component == null) return false;
                return _share.GetValue(component) is float share && share > 0f;
            }
            catch (Exception ex)
            {
                // Once: every craft with thrusters firing stays awake from here on, as without the switch
                _share = null;
                _gridClass = null;
                _unreadable = true;
                Log.Warn(ex, LogSource, "Could not read Water Mod's underwater share; craft with thrusters firing now stay awake.");
                return true;
            }
        }

        public static void OnWorldUnloading()
        {
            _looked = false;
            _unreadable = false;
            _gridClass = null;
            _share = null;
        }

        private static void Look()
        {
            _looked = true;
            try
            {
                var scripts = MyScriptManager.Static?.Scripts;
                if (scripts == null) return;
                _gridClass = WaterModCode.FindGridClass(scripts.Values);
                _share = _gridClass?.GetField("PercentUnderwater", BindingFlags.Instance | BindingFlags.Public);
                if (_gridClass != null && _share?.FieldType != typeof(float))
                {
                    _share = null;
                    Log.Warn(LogSource, "Water Mod has no PercentUnderwater share any more; craft on its water are not told apart from craft on land.");
                }
            }
            catch (Exception ex)
            {
                _share = null;
                Log.Warn(ex, LogSource, "Could not look up Water Mod's grid component.");
            }
        }
    }
}
