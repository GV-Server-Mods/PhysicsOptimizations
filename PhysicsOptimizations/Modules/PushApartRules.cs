namespace PhysicsOptimizer.Modules
{
    /// <summary>Where a grid sits relative to planet terrain, judged from the voxels themselves, not only the heightmap.</summary>
    public enum TerrainBurial
    {
        /// <summary>Grid centre above the original surface, or no planet.</summary>
        AboveSurface,
        /// <summary>Grid centre inside rock under undug terrain: really clipped in.</summary>
        Buried,
        /// <summary>Grid centre inside rock, but there is open air between it and the surface (a mine or tunnel).</summary>
        BuriedUnderDigging,
        /// <summary>Grid centre under the original surface but in open air: a dug pit, trench or tunnel.</summary>
        InDugSpace
    }

    /// <summary>What a blocked clang came from, for the log.</summary>
    public enum ClangCause
    {
        Unknown,
        /// <summary>The ship's own moving parts, or a ship docked to it.</summary>
        OwnPart,
        Ship,
        Station,
        Terrain,
        LooseObject
    }

    /// <summary>
    /// Push-apart decisions, kept free of game types for unit testing (GVK-Settings#916).
    /// The planet heightmap ignores digging, so "under the surface" alone never means buried.
    /// </summary>
    public static class PushApartRules
    {
        /// <summary>A centre less than this far under the heightmap counts as at the surface (voxel smoothing).</summary>
        public const double SurfaceMarginMeters = 1.0;

        public static TerrainBurial Classify(bool hasPlanet, double centerAltDiff, bool centerInRock, bool airAboveCenter)
        {
            if (!hasPlanet) return TerrainBurial.AboveSurface;
            if (centerInRock)
            {
                if (centerAltDiff >= 0.0) return TerrainBurial.AboveSurface;
                return airAboveCenter ? TerrainBurial.BuriedUnderDigging : TerrainBurial.Buried;
            }
            return centerAltDiff < -SurfaceMarginMeters ? TerrainBurial.InDugSpace : TerrainBurial.AboveSurface;
        }

        /// <summary>
        /// Where the "air above a buried centre" check reads the voxels: every 0.5 m for the first 4 m above the centre
        /// (a shallow pit or trench floor), then every 2 m, stopping half a metre short of the heightmap point, which is
        /// itself the solid/air boundary. A centre less than a metre under the surface gets no reads.
        /// </summary>
        public static double ColumnSampleDistance(int index) => index < 8 ? 0.5 * (index + 1) : 4.0 + 2.0 * (index - 7);

        /// <summary>How many column reads fit below the stop point for a centre this far under the heightmap.</summary>
        public static int ColumnSampleCount(double columnLength)
        {
            double stop = columnLength - 0.5;
            if (stop < 0.5) return 0;
            if (stop < 4.0) return (int)System.Math.Floor(stop / 0.5 + 1e-9);
            return 8 + (int)System.Math.Floor((stop - 4.0) / 2.0 + 1e-9);
        }

        /// <summary>Deeper than 128 m under the surface the column is not read and counts as open: never lifted that far.</summary>
        public static bool ColumnTooDeepToCheck(double columnLength) => columnLength > 128.0;

        /// <summary>Centre inside rock: rescue without waiting for penetration or clang, and ignore the drift gate.</summary>
        public static bool IsEmbedded(TerrainBurial burial) =>
            burial == TerrainBurial.Buried || burial == TerrainBurial.BuriedUnderDigging;

        /// <summary>Havok contact penetration a grid with its centre in rock still needs before it counts as embedded.</summary>
        public const float EmbeddedMinPenetrationMeters = 0.10f;

        /// <summary>
        /// Penetration kept for a grid's contact frame: Havok sends one contact point per callback, so a later contact in
        /// the same frame only replaces the stored one if it is deeper (more negative); a new frame starts over.
        /// </summary>
        public static float DeepestThisFrame(bool sameFrame, float storedDistance, float contactDistance) =>
            sameFrame ? System.Math.Min(storedDistance, contactDistance) : contactDistance;

        /// <summary>True if the contact just stored set the frame's deepest penetration (its normal becomes the escape normal).</summary>
        public static bool IsDeepestContact(float storedDistance, float contactDistance) => storedDistance == contactDistance;

        /// <summary>
        /// Centre in rock and the hull really pressed into the terrain. A centre point alone can fall inside a rock hump
        /// under a parked arch- or L-shaped ship that only rests on it.
        /// </summary>
        public static bool IsEmbeddedInRock(TerrainBurial burial, float recordedPenetration) =>
            IsEmbedded(burial) && recordedPenetration >= EmbeddedMinPenetrationMeters;

        /// <summary>Only undug rock above the grid allows the uncapped lift to the heightmap surface.</summary>
        public static bool AllowsSurfaceLift(TerrainBurial burial) => burial == TerrainBurial.Buried;

        /// <summary>The heightmap normal is a valid escape direction only where nobody has dug.</summary>
        public static bool UsesHeightmapNormal(TerrainBurial burial) =>
            burial == TerrainBurial.AboveSurface || burial == TerrainBurial.Buried;

        /// <summary>
        /// Give-up station conversion only above the original surface or buried in undug rock: never in dug ground, a
        /// shallow pit (centre less than a metre under the surface, which still counts as surface for pushing) included.
        /// </summary>
        public static bool AllowsStationOnGiveUp(TerrainBurial burial, double centerAltDiff, bool asteroidDugSpace) =>
            !asteroidDugSpace && (burial == TerrainBurial.Buried || (burial == TerrainBurial.AboveSurface && centerAltDiff >= 0.0));

        /// <summary>
        /// An asteroid has no heightmap, so it always counts as surface. A centre in open air with rock along at least
        /// four of the six axis directions is a cave or tunnel (or a deep crater), never stationed; a centre in rock is
        /// a grid clipped in, not a dug space.
        /// </summary>
        public static bool IsAsteroidDugSpace(bool centerInRock, int directionsWithRock) => !centerInRock && directionsWithRock >= 4;

        /// <summary>How far the asteroid cave check looks for rock: past the hull and a margin, capped at 100 m.</summary>
        public static double EnclosureReachMeters(double gridRadius) =>
            System.Math.Min(100.0, System.Math.Max(0.0, gridRadius) * 1.5 + 10.0);

        /// <summary>
        /// Where a capped nudge may end. From open air it never ends with the centre in rock (pushed into a tunnel wall).
        /// From rock it may end in rock, since a grid clipped into a mine wall or asteroid moves out in short steps, but
        /// never where it would count as buried under undug rock, which earns the lift through the rock. The lift to the
        /// surface ends above it by design.
        /// </summary>
        public static bool MayNudgeTo(bool liftToSurface, bool startInRock, bool endInRock, bool endBuried) =>
            liftToSurface || !endInRock || (startInRock && !endBuried);

        /// <summary>
        /// A grid that gave up without being stationed stays stood down until it has not asked for a push for this many
        /// frames (it left the terrain or was freed): at least 10 s, and four contact thresholds.
        /// </summary>
        public static ulong StandDownReleaseFrames(int pushApartThreshold) =>
            (ulong)System.Math.Max(600, 4 * System.Math.Max(0, pushApartThreshold));

        /// <summary>A construct with any static member (a station, a drill rig on one, a ship docked to one) is never pushed or converted.</summary>
        public static bool MayPushConstruct(bool anyMemberStatic, bool isPlayerRescue) => isPlayerRescue || !anyMemberStatic;

        /// <summary>
        /// Terrain contact by a moving part that carries a tool (a drill arm, a grinder on a hinge) never moves or
        /// stations the build carrying it: it works in rock on purpose. Other moving parts (trailers, mech legs) and the
        /// build's own body still count.
        /// </summary>
        public static bool MayPushForTerrainContact(bool anyMemberStatic, bool contactGridIsToolMovingPart) =>
            !anyMemberStatic && !contactGridIsToolMovingPart;

        /// <summary>
        /// The other body of a contact. Havok lists the two bodies in one fixed order and reports the contact to both
        /// grids, so for one of them "body 1" is itself: always reading body 1 hid one ship of every clanging pair.
        /// </summary>
        public static T OtherBody<T>(T self, T bodyA, T bodyB) where T : class => ReferenceEquals(bodyA, self) ? bodyB : bodyA;

        /// <summary>
        /// Which way a ship leaves the ship it is stuck in, from the offset between their centres (other to self). In
        /// gravity the lower one only moves sideways, never into the ground; straight underneath it stays put. Ships on
        /// the very same spot would both go the same way, so there the <paramref name="first"/> one goes up and the
        /// other stays (gravity) or goes down (space). Returns false for a ship that stays.
        /// </summary>
        public static bool SeparationDirection(double dx, double dy, double dz, bool hasGravity, double upX, double upY, double upZ, bool first,
            out double x, out double y, out double z)
        {
            x = y = z = 0.0;
            double length = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (length < 0.03)
            {
                if (hasGravity)
                {
                    if (!first) return false;
                    x = upX; y = upY; z = upZ;
                    return true;
                }
                y = first ? 1.0 : -1.0;
                return true;
            }

            x = dx / length; y = dy / length; z = dz / length;
            if (!hasGravity) return true;
            double rise = x * upX + y * upY + z * upZ;
            if (rise >= -0.1) return true;

            x -= upX * rise; y -= upY * rise; z -= upZ * rise;
            double level = System.Math.Sqrt(x * x + y * y + z * z);
            if (level <= 0.1)
            {
                x = y = z = 0.0;
                return false;
            }
            x /= level; y /= level; z /= level;
            return true;
        }

        /// <summary>
        /// Both ships of a stuck pair may become stations only if they belong to the same player, or neither belongs to a
        /// player (0 = NPC or nobody). Otherwise ramming could station somebody else's ship.
        /// </summary>
        public static bool MayAnchorPair(long playerOwnerA, long playerOwnerB) => playerOwnerA == playerOwnerB && playerOwnerA != UnclearOwner;

        /// <summary>No single owner: such a ship is never anchored together with another one.</summary>
        public const long UnclearOwner = -1;

        /// <summary>Who a grid belongs to, from its biggest owners (more than one on a tie): a player, 0 for NPCs or nobody, or unclear.</summary>
        public static long AnchorOwner(System.Collections.Generic.IReadOnlyList<long> biggestOwners, System.Func<long, bool> isPlayer)
        {
            if (biggestOwners == null) return 0L;
            foreach (long owner in biggestOwners)
            {
                if (isPlayer(owner)) return biggestOwners.Count == 1 ? owner : UnclearOwner;
            }
            return 0L;
        }

        /// <summary>
        /// A ship may slide along the ground and over small bumps, but not dig in: of the sampled blocks, those entering
        /// rock may outnumber those leaving it by one in fifty at most.
        /// </summary>
        public static bool MayMoveInRock(int samples, int entering, int leaving) => entering - leaving <= samples / 50;

        /// <summary>Push length for an attempt (1 = first): one, two, three times the base, up to the cap (0 = no cap).</summary>
        public static double PairPushMeters(double baseMeters, double maxMeters, int attempt)
        {
            double meters = baseMeters * System.Math.Max(1, attempt);
            return maxMeters > 0.0 ? System.Math.Min(meters, maxMeters) : meters;
        }

        /// <summary>How long the heartbeat keeps showing a clanger's last push-apart decision: 30 s.</summary>
        public const ulong VerdictFrames = 1800;

        /// <summary>What the heartbeat says push-apart did about an active clanger. Never empty, so silence is a finding too.</summary>
        public static string DescribeVerdict(bool pushApartOn, string verdict, ulong verdictFrame, ulong now, ClangCause lastCause)
        {
            if (!pushApartOn) return "switched off";
            bool fresh = !string.IsNullOrEmpty(verdict) && now >= verdictFrame && now - verdictFrame <= VerdictFrames;
            return fresh ? verdict : "nothing done, last clang was from " + DescribeCause(lastCause);
        }

        private static string DescribeCause(ClangCause cause)
        {
            switch (cause)
            {
                case ClangCause.OwnPart: return "its own moving parts or a docked ship, which are never pushed off";
                case ClangCause.Ship: return "another ship, too little or too short to act on";
                case ClangCause.Station: return "a station, which ships are never pushed off";
                case ClangCause.Terrain: return "terrain, not stuck in it";
                case ClangCause.LooseObject: return "a loose object";
                default: return "an unknown object";
            }
        }

        /// <summary>Why a stuck pair of ships is left alone, for the log.</summary>
        public static string DescribeHold(PairHold hold)
        {
            switch (hold)
            {
                case PairHold.Joined: return "the two ships are docked or locked to each other";
                case PairHold.Station: return "one of them is joined to a station";
                case PairHold.Docked: return "one of them is docked or locked to a third ship";
                default: return "";
            }
        }

        private static readonly string[] ToolNameParts = { "drill", "grinder", "welder", "multitool", "salvage" };

        /// <summary>
        /// True if a block subtype names a ship tool. Modded tools (ToolCore drills, grinders, welders and salvage beams)
        /// are often conveyor sorters, so the vanilla tool type alone misses them.
        /// </summary>
        public static bool IsToolSubtype(string subtypeName)
        {
            if (string.IsNullOrEmpty(subtypeName)) return false;
            foreach (string part in ToolNameParts)
            {
                if (subtypeName.IndexOf(part, System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether the moving part touching rock is exempt. The main grid is the vehicle itself even when it hangs on
        /// an upside-down rotor; any other part joined by a piston, rotor or hinge (either end) is exempt only if its
        /// branch (the grids reached through joints without passing the main grid) carries a tool.
        /// </summary>
        public static bool IsToolMovingPart(bool isMovingPart, bool isMainGrid, bool toolInBranch) =>
            isMovingPart && !isMainGrid && toolInBranch;

        /// <summary>
        /// The terrain contact fix looks for a rock ceiling only in dug ground: a region dug this session, or a contact
        /// more than a metre under the original surface (a tunnel or pit from any session). Untouched hillsides keep
        /// master's behaviour: no ceiling read, the contact is turned.
        /// </summary>
        public static bool ContactFixChecksCeiling(bool regionDugThisSession, double contactAltDiff) =>
            regionDugThisSession || contactAltDiff < -SurfaceMarginMeters;

        /// <summary>
        /// Where it checks, the terrain contact fix turns a contact outward only with no rock 1 m above the contact
        /// point: rock there is a cave or tunnel ceiling, and turning a ceiling contact upward pushes the grid into it.
        /// </summary>
        public static bool ContactFixMayRedirect(bool checksCeiling, bool rockAboveContact) => !checksCeiling || !rockAboveContact;

        /// <summary>How long a contact cell's ceiling answer is reused: half a second, so a cell is read about twice a second.</summary>
        public const ulong CeilingCacheFrames = 30;

        public static bool CeilingCacheValid(ulong entryFrame, ulong currentFrame) =>
            currentFrame >= entryFrame && currentFrame - entryFrame < CeilingCacheFrames;

        /// <summary>The terrain contact fix treats a grid as sunk into terrain only when its centre is in undug rock.</summary>
        public static bool IsSubmergedForContactFix(TerrainBurial burial) => burial == TerrainBurial.Buried;
    }

    /// <summary>
    /// Which switches stop which Grid Defender feature (GVK-Settings#916). The master switch and the Grid Defender
    /// switch stop every feature under them, each feature's own switch stops only that feature.
    /// </summary>
    public static class FeatureGates
    {
        public static bool PushApart(bool master, bool defender, bool pushApart) => master && defender && pushApart;
        public static bool TerrainContactFix(bool master, bool defender, bool arbitrator) => master && defender && arbitrator;
        public static bool ArmorShielding(bool master, bool defender, bool armor) => master && defender && armor;

        /// <summary>
        /// Detach and split refresh of subgrid collision groups: runs while the utility subgrid mask is on, and after
        /// any mask was applied this session even with the switches off, since masks stay on the grids.
        /// </summary>
        public static bool SubgridDetachRefresh(bool master, bool physics, bool stabilizer, bool stabilization, bool mask, bool anyMaskApplied) =>
            (master && physics && stabilizer && stabilization && mask) || anyMaskApplied;

        /// <summary>Crash crater suppression has its own switch under the master switch; off brings craters back at once.</summary>
        public static bool CutoutSuppression(bool master, bool suppress) => master && suppress;
    }
}
