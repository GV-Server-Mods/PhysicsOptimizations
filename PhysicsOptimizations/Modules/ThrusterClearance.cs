using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Sandbox;
using Sandbox.Game;
using Sandbox.Engine.Utils;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using VRage.Game.ModAPI;
using VRage.Game;
using VRageMath;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Services;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Thruster Clearance: replaces Keen's volumetric thruster flame damage shape-casts with tiered
    /// 1/5/9-ray nozzle raycasts as long as the vanilla flame. Optimized mode vaporizes the ship's own
    /// blocks out to the longest the flame can flicker, so the same blocks go every time; external grids are immune, except foreign grids held only by landing
    /// gear, which burn at the vanilla rate. VanillaLike burns everything at the vanilla rate.
    /// </summary>
    public static class ThrusterClearance
    {
        private const string LogSource = "ThrusterClearance";

        private static readonly ConcurrentDictionary<long, ulong> _activeThrusterIds = new();
        private static ulong _lastPruneFrame;

        public static int ActiveThrustersCount
        {
            get
            {
                ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                if (currentFrame > _lastPruneFrame + 60)
                {
                    _lastPruneFrame = currentFrame;
                    foreach (var kvp in _activeThrusterIds)
                    {
                        if (currentFrame > kvp.Value + 120)
                        {
                            _activeThrusterIds.TryRemove(kvp.Key, out _);
                        }
                    }
                }
                return _activeThrusterIds.Count;
            }
        }

        [ThreadStatic]
        private static List<MyPhysics.HitInfo> _thrusterHitList;

        // Per-flame dedupe of blocks/characters already damaged - parallel rays must not multi-hit the same target.
        [ThreadStatic]
        private static HashSet<object> _thrusterDamageTargets;

        [ThreadStatic]
        private static List<Vector3I> _thrusterRayCells;

        // Large but finite: float.MaxValue overflows Keen's damage pipeline into Infinity/NaN.
        private const float MaxVaporizeDamage = 1e9f;

        public static void RegisterPatches(PatchContext ctx)
        {
            try
            {
                var targetMethod = typeof(MyThrust).GetMethod("ThrustDamageAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                                ?? typeof(MyThrust).GetMethod("DamageGrid", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (targetMethod != null)
                {
                    var prefixMethod = typeof(ThrusterClearance).GetMethod(nameof(ThrustDamagePrefix), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(targetMethod).Prefixes.Add(prefixMethod);
                    PatchConflictAudit.RegisterTarget(targetMethod);
                    Log.Info(LogSource, $"Registered {targetMethod.Name} for Thruster Clearance Optimizer.");
                }
                else
                {
                    Log.Warn(LogSource, "No thruster damage method found (ThrustDamageAsync/DamageGrid); Thruster Clearance inactive. Keen renamed it?");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to patch MyThrust for Thruster Clearance Optimizer!");
            }
        }

        public static bool ThrustDamagePrefix(MyThrust __instance, uint dmgTimeMultiplier)
        {
            var config = PhysicsOptimizerPlugin.Instance?.Config;
            if (config == null || !config.Enabled || !config.EnablePhysicsOptimizations || !config.EnableThrusterClearance) return true;

            if (__instance == null || __instance.Closed || __instance.CubeGrid == null || __instance.BlockDefinition == null) return false;

            // Vanilla returns early here and deals no damage
            if (!MySession.Static.ThrusterDamage || !__instance.IsWorking) return true;

            // Idle thrusters burn what touches the nozzle, as in vanilla, unless this fake is off
            if (__instance.CurrentStrength <= 0f && !MyFakes.INACTIVE_THRUSTER_DMG) return false;

            _activeThrusterIds[__instance.EntityId] = MySandboxGame.Static?.SimulationFrameCounter ?? 0;

            try
            {
                var flames = __instance.Flames;
                if (flames.Count == 0)
                {
                    // Fallback to vanilla if block definition has no recognized flame dummies
                    return true;
                }

                MatrixD worldMatrix = __instance.WorldMatrix;
                float flameDamageScale = __instance.BlockDefinition.FlameDamageLengthScale;
                float damage = __instance.BlockDefinition.FlameDamage * dmgTimeMultiplier;
                float longestThrust = ThrusterClearanceRules.GetLongestThrustLength(__instance.CurrentStrength, __instance.BlockDefinition.FlameLengthScale);

                for (int f = 0; f < flames.Count; f++)
                {
                    var flame = flames[f];
                    if (!flame.HasDamage) continue;

                    (_thrusterDamageTargets ??= []).Clear();

                    Vector3D flameStart = Vector3D.Transform(flame.Position, worldMatrix);
                    Vector3D flameDir = Vector3D.TransformNormal(flame.Direction, worldMatrix);
                    if (flameDir.LengthSquared() < 0.0001)
                        flameDir = worldMatrix.Forward;
                    else
                        flameDir.Normalize();

                    float radius = flame.Radius;
                    float burnReach = ThrusterClearanceRules.GetFlameReach(__instance.ThrustLengthRand, radius, flameDamageScale);
                    float vaporizeReach = config.ThrusterDamageMode == ThrusterDamageMode.Optimized
                        ? ThrusterClearanceRules.GetFlameReach(longestThrust, radius, flameDamageScale)
                        : 0f;
                    if (burnReach <= 0f && vaporizeReach <= 0f) continue;

                    if (radius <= 0.75f)
                    {
                        // Small nozzle (<= 1.5m diameter): Single center ray
                        CastThrusterRay(flameStart, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                    }
                    else if (radius <= 2.0f)
                    {
                        // Medium nozzle (1.5m - 4.0m diameter): 5-ray crosshair (center + 4 cardinal offsets)
                        Vector3D right = Vector3D.CalculatePerpendicularVector(flameDir);
                        Vector3D up = Vector3D.Cross(flameDir, right);
                        float offset = 0.7f * radius;

                        CastThrusterRay(flameStart, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart + right * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart - right * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart + up * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart - up * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                    }
                    else
                    {
                        // Giant / Titan nozzle (> 4.0m diameter): 9-ray radial fan
                        // Eliminates all diagonal corner blind spots on square/rectangular thrusters
                        Vector3D right = Vector3D.CalculatePerpendicularVector(flameDir);
                        Vector3D up = Vector3D.Cross(flameDir, right);
                        float offset = 0.75f * radius;
                        float diagOffset = offset * 0.7071f;

                        CastThrusterRay(flameStart, flameDir, burnReach, vaporizeReach, damage, __instance, config);

                        // Cardinal rays
                        CastThrusterRay(flameStart + right * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart - right * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart + up * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart - up * offset, flameDir, burnReach, vaporizeReach, damage, __instance, config);

                        // Diagonal rays
                        CastThrusterRay(flameStart + (right + up) * diagOffset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart + (right - up) * diagOffset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart + (-right + up) * diagOffset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                        CastThrusterRay(flameStart + (-right - up) * diagOffset, flameDir, burnReach, vaporizeReach, damage, __instance, config);
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "[ThrusterClearance] Error in raycast clearance; falling back to vanilla.");
                return true;
            }
        }

        private static void CastThrusterRay(Vector3D start, Vector3D dir, float burnReach, float vaporizeReach, float damage, MyThrust thruster, PhysicsOptimizerConfig config)
        {
            _thrusterHitList ??= [];
            _thrusterHitList.Clear();

            Vector3D rayStart = start - dir * ThrusterClearanceRules.GetRayBackoff(thruster.CubeGrid.GridSize);
            Vector3D vaporizeEnd = start + dir * vaporizeReach;
            MyPhysics.CastRay(rayStart, start + dir * Math.Max(burnReach, vaporizeReach), _thrusterHitList, MyPhysics.CollisionLayers.DefaultCollisionLayer);

            for (int i = 0; i < _thrusterHitList.Count; i++)
            {
                var hit = _thrusterHitList[i];
                var hitEntity = hit.HkHitInfo.GetHitEntity();
                if (hitEntity == null) continue;

                double distance = Vector3D.Dot(hit.Position - start, dir);

                if (hitEntity is IMyCharacter character)
                {
                    if (distance > burnReach || !_thrusterDamageTargets.Add(character)) continue;
                    character.DoDamage(50f, MyDamageType.Environment, true, null, thruster.EntityId);
                    continue;
                }

                if (hitEntity is MyCubeGrid hitGrid)
                {
                    var link = GetConstructLink(hitGrid, thruster);
                    var action = ThrusterClearanceRules.GetFlameDamageAction(link, config.ThrusterDamageMode == ThrusterDamageMode.Optimized);

                    Vector3I blockPos = hitGrid.WorldToGridInteger(hit.Position + dir * 0.1f);

                    if (action == ThrusterFlameAction.Vaporize)
                    {
                        if (distance <= vaporizeReach)
                            VaporizeAlongRay(hitGrid, hit, blockPos, vaporizeEnd, thruster, config);
                        continue;
                    }

                    if (distance > burnReach) continue;

                    var block = hitGrid.GetCubeBlock(blockPos);

                    if (block == null) continue;

                    // Critical safety guard: NEVER damage the thruster itself
                    if (ReferenceEquals(block, thruster.SlimBlock)) continue;

                    if (!_thrusterDamageTargets.Add(block)) continue;

                    if (action == ThrusterFlameAction.VanillaRate)
                    {
                        if (!ThrusterClearanceRules.CanBurn(thruster.CubeGrid.GridSizeEnum == MyCubeSize.Large, block.BlockDefinition.DeformationRatio)) continue;

                        block.DoDamage(damage, MyDamageType.Thruster, true, null, thruster.EntityId);

                        if (link != ConstructLink.Own && config.EnableDebugLogging && config.LogThrusterClearance)
                        {
                            Log.Info(LogSource, $"[ThrusterClearance] Applied vanilla-rate thermal damage ({damage:F1}) to external grid '{hitGrid.DisplayName}'.");
                        }
                    }
                }
            }

            _thrusterHitList.Clear();
        }

        /// <summary>
        /// The game merges neighbouring armor cubes into one physics box, and a ray reports that box once, at its
        /// front face. Vaporizes every block of the hit box along the rest of the flame, not just the front one.
        /// </summary>
        private static void VaporizeAlongRay(MyCubeGrid grid, MyPhysics.HitInfo hit, Vector3I hitCell, Vector3D end, MyThrust thruster, PhysicsOptimizerConfig config)
        {
            Vector3I min = hitCell, max = hitCell;
            var shape = grid.Physics?.Shape;
            if (shape != null && hit.HkHitInfo.ShapeKeyCount > 0)
                shape.GetShapeBounds(hit.HkHitInfo.GetShapeKey(0), out min, out max);

            var cells = _thrusterRayCells ??= [];
            grid.RayCastCells(hit.Position, end, cells);
            cells.Add(hitCell);

            for (int i = 0; i < cells.Count; i++)
            {
                Vector3I cell = cells[i];
                if (cell != hitCell && !cell.IsInsideInclusiveEnd(min, max)) continue;

                var block = grid.GetCubeBlock(cell);

                // Critical safety guard: NEVER damage the thruster itself
                if (block == null || ReferenceEquals(block, thruster.SlimBlock)) continue;
                if (!_thrusterDamageTargets.Add(block)) continue;

                // Not Deformation: Layered Armor Occlusion can cancel that type.
                block.DoDamage(MaxVaporizeDamage, MyDamageType.Thruster, true, null, thruster.EntityId);
                PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementThrusterObstructionsVaporized();

                if (config.EnableDebugLogging && config.LogThrusterClearance)
                    Log.Info(LogSource, $"[ThrusterClearance] Vaporized own-construct obstruction on '{grid.DisplayName}'.");
            }
        }

        private static ConstructLink GetConstructLink(MyCubeGrid hitGrid, MyThrust thruster)
        {
            var thrusterGrid = thruster.CubeGrid;
            if (hitGrid == thrusterGrid) return ConstructLink.Own;

            var groups = MyCubeGridGroups.Static;
            bool samePhysical = groups.Physical.GetGroup(hitGrid) == groups.Physical.GetGroup(thrusterGrid);
            if (!samePhysical) return ConstructLink.External;

            bool sameMechanical = groups.Mechanical.GetGroup(hitGrid) == groups.Mechanical.GetGroup(thrusterGrid);
            bool sameLogical = !sameMechanical && groups.Logical.GetGroup(hitGrid) == groups.Logical.GetGroup(thrusterGrid);
            bool sharesOwner = !sameMechanical && !sameLogical && SharesOwner(hitGrid, thruster.OwnerId);
            return ThrusterClearanceRules.ClassifyConstructLink(false, true, sameMechanical, sameLogical, sharesOwner);
        }

        private static bool SharesOwner(MyCubeGrid grid, long ownerId)
        {
            if (ownerId == 0) return false;
            var owners = grid.BigOwners;
            if (owners == null || owners.Count == 0) return false;

            var factions = MySession.Static?.Factions;
            long factionId = factions?.TryGetPlayerFaction(ownerId)?.FactionId ?? 0;
            for (int i = 0; i < owners.Count; i++)
            {
                long other = owners[i];
                long otherFactionId = factionId != 0 && other != 0
                    ? (factions.TryGetPlayerFaction(other)?.FactionId ?? 0)
                    : 0;
                if (ThrusterClearanceRules.IsSameOwnerOrFaction(ownerId, factionId, other, otherFactionId))
                    return true;
            }
            return false;
        }


    }
}
