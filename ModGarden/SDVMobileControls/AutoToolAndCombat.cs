using System;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.BellsAndWhistles;
using StardewValley.Buildings;
using StardewValley.GameData.Buildings;
using StardewValley.GameData.Crops;
using StardewValley.Locations;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace SDVMobileControls
{
    internal enum TileActionKind
    {
        None = 0,
        UseTool = 1,   // ButtonX (Pickaxe, Axe, Hoe, WateringCan, Scythe, Weapon)
        Interact = 2   // ButtonA (NPC, Chest, Door, Harvest, Forage, Machine, Plant, ShippingBin, Furniture, MineLadder)
    }

    internal struct TileIntent
    {
        public TileActionKind Kind;
        public int PreferredToolSlot; // -1 = keep current tool
        public bool StopAdjacent;
        public bool Repeatable;       // Auto-repeat 1-tap chop/mine/fight until broken or defeated
        public bool PreferCardinal;   // Walk squarely onto a cardinal tile (N/S/E/W) for Mailboxes, Doors, Buildings
        public bool AllowSameTile;    // Allow triggering when standing directly on target tile (cheb == 0: crops, monsters, ladders, beds)
        public bool HasResolvedTile;  // True when tapping a tall sprite or multi-tile building -> resolves to nearest actionable base tile
        public Point ResolvedTile;
    }

    internal static class AutoToolAndCombat
    {
        public static TileIntent InspectTile(GameLocation loc, Point tile, Farmer who, bool autoTool)
        {
            var intent = new TileIntent { Kind = TileActionKind.None, PreferredToolSlot = -1, StopAdjacent = false };
            if (loc == null || who == null)
                return intent;

            Vector2 tv = new Vector2(tile.X, tile.Y);
            Vector2 tileCenter = new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f);

            // 0. Playable Event / Festival support (Game1.eventUp && CurrentEvent.playerControlSequence):
            //    During festivals (Egg Festival, Luau, Fair, Spirit's Eve, Feast of the Winter Star, Ice Festival…),
            //    villagers live in CurrentEvent.actors and interactive props/eggs live in CurrentEvent.props!
            if (Game1.eventUp)
            {
                try
                {
                    Event ev = Game1.CurrentEvent;
                    if (ev != null && ev.playerControlSequence)
                    {
                        if (ev.actors != null)
                        {
                            NPC evHitNpc = null;
                            float bestEvNpcD = 78f;
                            for (int i = 0; i < ev.actors.Count; i++)
                            {
                                NPC npc = ev.actors[i];
                                if (npc == null || npc is Monster)
                                    continue;
                                Rectangle nbb = npc.GetBoundingBox();
                                Rectangle nSprite = new Rectangle(nbb.X - 12, nbb.Y - 48, nbb.Width + 24, nbb.Height + 56);
                                float d = nSprite.Contains((int)tileCenter.X, (int)tileCenter.Y)
                                    ? 0f
                                    : Vector2.Distance(nbb.Center.ToVector2(), tileCenter);
                                if (d < bestEvNpcD)
                                {
                                    bestEvNpcD = d;
                                    evHitNpc = npc;
                                }
                            }
                            if (evHitNpc != null)
                            {
                                Rectangle nbb = evHitNpc.GetBoundingBox();
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.AllowSameTile = true;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = new Point((int)Math.Floor(nbb.Center.X / 64f), (int)Math.Floor(nbb.Center.Y / 64f));
                                return intent;
                            }
                        }

                        if (ev.props != null)
                        {
                            for (int i = 0; i < ev.props.Count; i++)
                            {
                                SObject prop = ev.props[i];
                                if (prop != null && prop.TileLocation == tv)
                                {
                                    intent.Kind = TileActionKind.Interact;
                                    intent.StopAdjacent = true;
                                    intent.AllowSameTile = true;
                                    return intent;
                                }
                            }
                        }

                        if (!string.IsNullOrEmpty(loc.doesTileHaveProperty(tile.X, tile.Y, "Action", "Buildings")))
                        {
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = true;
                            return intent;
                        }

                        // Unless the festival explicitly enables tools (e.g. Ice Festival fishing contest), skip normal world tool targets
                        if (!ev.canPlayerUseTool())
                            return intent;
                    }
                }
                catch { }
            }

            // 1. Living monster near tapped tile
            Monster tappedMonster = FindMonsterNear(loc, tileCenter, 78f);
            if (tappedMonster != null)
            {
                intent.Kind = TileActionKind.UseTool;
                intent.StopAdjacent = true;
                intent.Repeatable = true;
                intent.AllowSameTile = true;
                if (autoTool)
                    intent.PreferredToolSlot = FindBestWeaponSlot(who);
                return intent;
            }

            // 2. NPC (including Dog/Cat Pet!) near tapped tile -> talk / gift / pet
            if (loc.characters != null)
            {
                NPC hitNpc = null;
                float bestNpcD = 78f;
                foreach (NPC npc in loc.characters)
                {
                    if (npc == null || npc is Monster)
                        continue;
                    Rectangle nbb = npc.GetBoundingBox();
                    // Also cover upper body/head of standing NPCs & Pets (48px above feet!)
                    Rectangle nSprite = new Rectangle(nbb.X - 12, nbb.Y - 48, nbb.Width + 24, nbb.Height + 56);
                    float d = nSprite.Contains((int)tileCenter.X, (int)tileCenter.Y)
                        ? 0f
                        : Vector2.Distance(nbb.Center.ToVector2(), tileCenter);
                    if (d < bestNpcD)
                    {
                        bestNpcD = d;
                        hitNpc = npc;
                    }
                }
                if (hitNpc != null)
                {
                    Rectangle nbb = hitNpc.GetBoundingBox();
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.AllowSameTile = true;
                    intent.HasResolvedTile = true;
                    intent.ResolvedTile = new Point((int)Math.Floor(nbb.Center.X / 64f), (int)Math.Floor(nbb.Center.Y / 64f));
                    return intent;
                }
            }

            // 2b. FarmAnimal near tapped tile -> pet first (using full sprite/cursor hitbox!), then auto-select Milk Pail / Shears if ready!
            try
            {
                if (loc.Animals != null && loc.Animals.Length > 0)
                {
                    FarmAnimal hitAnimal = null;
                    float bestD = 88f;
                    foreach (FarmAnimal animal in loc.Animals.Values)
                    {
                        if (animal == null) continue;
                        Rectangle bb = animal.GetBoundingBox();
                        Rectangle petBox = animal.GetCursorPetBoundingBox();
                        petBox.Inflate(16, 16);
                        float d = (bb.Contains((int)tileCenter.X, (int)tileCenter.Y) || petBox.Contains((int)tileCenter.X, (int)tileCenter.Y))
                            ? 0f
                            : Vector2.Distance(bb.Center.ToVector2(), tileCenter);
                        if (d < bestD)
                        {
                            bestD = d;
                            hitAnimal = animal;
                        }
                    }
                    if (hitAnimal != null)
                    {
                        Rectangle bb = hitAnimal.GetBoundingBox();
                        intent.StopAdjacent = true;
                        intent.AllowSameTile = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = new Point((int)Math.Floor(bb.Center.X / 64f), (int)Math.Floor(bb.Center.Y / 64f));
                        if (!hitAnimal.wasPet.Value)
                        {
                            intent.Kind = TileActionKind.Interact;
                            return intent;
                        }
                        if (autoTool && !string.IsNullOrEmpty(hitAnimal.currentProduce.Value))
                        {
                            int mpSlot = FindToolSlot<MilkPail>(who);
                            if (mpSlot >= 0 && who.Items[mpSlot] is MilkPail mp && hitAnimal.CanGetProduceWithTool(mp))
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.PreferredToolSlot = mpSlot;
                                return intent;
                            }
                            int shSlot = FindToolSlot<Shears>(who);
                            if (shSlot >= 0 && who.Items[shSlot] is Shears sh && hitAnimal.CanGetProduceWithTool(sh))
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.PreferredToolSlot = shSlot;
                                return intent;
                            }
                        }
                        intent.Kind = TileActionKind.Interact;
                        return intent;
                    }
                }
            }
            catch { }

            int chebDist = Math.Max(Math.Abs(tile.X - who.TilePoint.X), Math.Abs(tile.Y - who.TilePoint.Y));

            // 3. ResourceClump (stump, hollow log, boulder, meteorite, mine rock, and modded clumps)
            if (loc.resourceClumps != null)
            {
                foreach (ResourceClump rc in loc.resourceClumps)
                {
                    if (rc != null && rc.occupiesTile(tile.X, tile.Y))
                    {
                        int idx = rc.parentSheetIndex.Value;
                        bool isWood = rc is GiantCrop ||
                                      idx == ResourceClump.stumpIndex ||
                                      idx == ResourceClump.hollowLogIndex ||
                                      idx == ResourceClump.greenRainBush1Index ||
                                      idx == ResourceClump.greenRainBush2Index ||
                                      IsModdedWoodResourceClump(rc);
                        bool isKnownVanillaRock = idx == ResourceClump.boulderIndex ||
                                                  idx == ResourceClump.meteoriteIndex ||
                                                  idx == ResourceClump.quarryBoulderIndex ||
                                                  idx == ResourceClump.mineRock1Index ||
                                                  idx == ResourceClump.mineRock2Index ||
                                                  idx == ResourceClump.mineRock3Index ||
                                                  idx == ResourceClump.mineRock4Index;
                        int toolSlot;
                        if (autoTool)
                        {
                            // For unknown modded ResourceClumps (neither wood keyword nor known rock), respect player's held Axe/Pickaxe if equipped
                            if (!isWood && !isKnownVanillaRock && (who.CurrentTool is Axe || who.CurrentTool is Pickaxe))
                                toolSlot = who.CurrentToolIndex;
                            else
                                toolSlot = isWood ? FindToolSlot<Axe>(who) : FindToolSlot<Pickaxe>(who);
                        }
                        else
                        {
                            bool validManual = isWood
                                ? (who.CurrentTool is Axe)
                                : (isKnownVanillaRock ? (who.CurrentTool is Pickaxe) : (who.CurrentTool is Pickaxe || who.CurrentTool is Axe));
                            toolSlot = validManual ? who.CurrentToolIndex : -1;
                        }
                        if (toolSlot < 0)
                            return intent;

                        int reqUpgrade = 0;
                        if (idx == ResourceClump.stumpIndex) reqUpgrade = 1;       // Copper Axe
                        else if (idx == ResourceClump.hollowLogIndex) reqUpgrade = 2; // Steel Axe
                        else if (idx == ResourceClump.boulderIndex) reqUpgrade = 2;   // Steel Pickaxe
                        else if (idx == ResourceClump.meteoriteIndex) reqUpgrade = 3; // Gold Pickaxe

                        Tool chosen = (toolSlot >= 0 && toolSlot < who.Items.Count) ? who.Items[toolSlot] as Tool : null;
                        bool strongEnough = chosen != null && chosen.UpgradeLevel >= reqUpgrade;

                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.Repeatable = strongEnough; // 1 feedback swing only if tool tier is too low!
                        intent.PreferredToolSlot = autoTool ? toolSlot : -1;
                        return intent;
                    }
                }
            }

            // 4. Objects on tile (chests, machines, IndoorPot, Sign, Mannequin, breakable mine barrels, stones, twigs, weeds, forageables, artifact spots, and ALL modded interactive objects)
            if (loc.objects != null && loc.objects.TryGetValue(tv, out SObject obj) && obj != null)
            {
                if (obj is BreakableContainer)
                {
                    int slot = autoTool ? FindScytheOrWeaponSlot(who) : -1;
                    if (autoTool && slot < 0) slot = FindToolSlot<Pickaxe>(who);
                    if (autoTool && slot < 0) slot = FindToolSlot<Axe>(who);
                    intent.Kind = TileActionKind.UseTool;
                    intent.StopAdjacent = true;
                    intent.Repeatable = false;
                    intent.PreferredToolSlot = autoTool ? slot : -1;
                    return intent;
                }

                // IndoorPot (Garden Pot): harvest ripe crop, auto-water dry crop, plant/fertilize, or interact!
                if (obj is IndoorPot pot)
                {
                    HoeDirt potDirt = pot.hoeDirt.Value;
                    if (potDirt?.crop != null)
                    {
                        if (potDirt.readyForHarvest())
                        {
                            bool scytheHarvest = potDirt.crop.GetHarvestMethod() == HarvestMethod.Scythe;
                            if (scytheHarvest)
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.StopAdjacent = true;
                                if (autoTool)
                                    intent.PreferredToolSlot = FindScytheOrWeaponSlot(who);
                            }
                            else
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                            }
                            return intent;
                        }
                        if (!potDirt.crop.dead.Value && potDirt.state.Value == 0)
                        {
                            // Bug #49: Use 1.6 HoeDirt.CanApplyFertilizer so Speed-Gro/Retaining Soil work on sprouted crops too
                            if (who.ActiveObject != null && who.ActiveObject.Category == SObject.fertilizerCategory &&
                                SafeCanApplyFertilizer(potDirt, who.ActiveObject.QualifiedItemId))
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                return intent;
                            }
                            int wc = autoTool ? FindToolSlot<WateringCan>(who) : (who.CurrentTool is WateringCan ? who.CurrentToolIndex : -1);
                            if (wc >= 0)
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.StopAdjacent = true;
                                intent.PreferredToolSlot = autoTool ? wc : -1;
                                return intent;
                            }
                        }
                        if (potDirt.crop.dead.Value)
                        {
                            intent.Kind = TileActionKind.UseTool;
                            intent.StopAdjacent = true;
                            if (autoTool)
                                intent.PreferredToolSlot = FindScytheOrWeaponSlot(who);
                            return intent;
                        }
                    }
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    return intent;
                }

                if (obj is Chest || obj is Furniture || obj is CrabPot ||
                    obj is Sign || obj is Mannequin || obj is ItemPedestal ||
                    obj is MiniJukebox || obj is Phone || obj is Workbench ||
                    obj is WoodChipper || obj is Cask ||
                    (obj is Fence fenceObj && fenceObj.isGate.Value) ||
                    obj.readyForHarvest.Value || obj.IsSpawnedObject)
                {
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.AllowSameTile = obj.IsSpawnedObject || (obj is Fence);
                    return intent;
                }

                if (obj.QualifiedItemId == "(O)590" || obj.QualifiedItemId == "(O)SeedSpot")
                {
                    int hoeSlot = autoTool ? FindToolSlot<Hoe>(who) : (who.CurrentTool is Hoe ? who.CurrentToolIndex : -1);
                    if (hoeSlot < 0) return intent;
                    intent.Kind = TileActionKind.UseTool;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = true;
                    intent.PreferredToolSlot = autoTool ? hoeSlot : -1;
                    return intent;
                }

                if (obj.IsBreakableStone() || obj.Name == "Stone" || obj.QualifiedItemId == "(O)25")
                {
                    int pickSlot = autoTool ? FindToolSlot<Pickaxe>(who) : (who.CurrentTool is Pickaxe ? who.CurrentToolIndex : -1);
                    if (pickSlot < 0) return intent;
                    intent.Kind = TileActionKind.UseTool;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = true;
                    intent.Repeatable = true;
                    intent.PreferredToolSlot = autoTool ? pickSlot : -1;
                    return intent;
                }

                if (obj.IsTwig() || obj.Name == "Twig")
                {
                    int axeSlot = autoTool ? FindToolSlot<Axe>(who) : (who.CurrentTool is Axe ? who.CurrentToolIndex : -1);
                    if (axeSlot < 0) return intent;
                    intent.Kind = TileActionKind.UseTool;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = true;
                    intent.Repeatable = false; // Twigs break in 1 hit — no wasted follow-up swing!
                    intent.PreferredToolSlot = autoTool ? axeSlot : -1;
                    return intent;
                }

                if (obj.IsWeeds())
                {
                    intent.Kind = TileActionKind.UseTool;
                    intent.StopAdjacent = true;
                    intent.AllowSameTile = true;
                    if (autoTool)
                        intent.PreferredToolSlot = FindScytheOrWeaponSlot(who);
                    return intent;
                }

                // Bug #15: Use side-effect-free machine/object checks when tapping from afar (chebDist > 1).
                // Only invoke checkForAction(justChecking: true) / performObjectDropInAction(probe: true) when adjacent (chebDist <= 1),
                // preventing modded machines/prefixes that ignore probe flags from triggering menus/sounds/item consumption from across the map!
                bool hasMachineOrState = obj.bigCraftable.Value ||
                                         obj.heldObject.Value != null ||
                                         obj.MinutesUntilReady > 0 ||
                                         SafeHasMachineData(obj);
                bool modInteractive =
                    hasMachineOrState ||
                    SafeIsObjectActionable(obj, who) ||
                    (!(obj is Fence) && !SafeIsObjectPassable(obj)) ||
                    (chebDist <= 1 && (SafeCheckForActionProbe(obj, who) ||
                                       (who.ActiveObject != null && SafeDropInProbe(obj, who.ActiveObject, who))));
                if (modInteractive)
                {
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.AllowSameTile = SafeIsObjectPassable(obj);
                    return intent;
                }
            }

            // 4a. Map Seats (Town benches, Saloon chairs/stools, Beach seats, SVE/Ridgeside/modded MapSeats — ISittable!)
            try
            {
                if (loc.mapSeats != null && loc.mapSeats.Count > 0)
                {
                    MapSeat hitSeat = null;
                    Point hitSeatTile = tile;
                    for (int si = 0; si < loc.mapSeats.Count; si++)
                    {
                        MapSeat seat = loc.mapSeats[si];
                        if (seat == null)
                            continue;
                        bool blocked = false;
                        try { blocked = seat.IsBlocked(loc); } catch { }
                        if (blocked)
                            continue;
                        if (seat.OccupiesTile(tile.X, tile.Y))
                        {
                            hitSeat = seat;
                            hitSeatTile = tile;
                            break;
                        }
                        // Also allow tapping upper backrest 1 tile above seat when tapped tile is blocked or has a Front-layer sprite
                        if (seat.OccupiesTile(tile.X, tile.Y + 1) &&
                            (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who) || HasFrontLayerTile(loc, tile.X, tile.Y)))
                        {
                            hitSeat = seat;
                            hitSeatTile = new Point(tile.X, tile.Y + 1);
                            break;
                        }
                    }

                    if (hitSeat != null)
                    {
                        // NOTE: ISittable.GetSeatBounds() returns TILE coordinates (not world pixels)!
                        Rectangle sb = hitSeat.GetSeatBounds();
                        Point bestSeatTile = (sb.Width > 0 && sb.Height > 0)
                            ? FindClosestTileInTileRect(sb, who.TilePoint)
                            : hitSeatTile;
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.AllowSameTile = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = bestSeatTile;
                        return intent;
                    }
                }
            }
            catch { }

            // 4b. Placed Interior / Exterior Furniture (Chairs, Benches, Couches, Stools, TV, Bed, Dresser, FishTank,
            //     Catalogue, Lamp, Fireplace, Tables, Bookcase, Wall Decor, AND ALL modded Furniture / ISittable!)
            //     Skip rugs on quick tap so walking across rugs works normally (long-press picks up rugs!).
            try
            {
                if (loc.furniture != null && loc.furniture.Count > 0)
                {
                    Furniture hitFurn = null;
                    for (int fi = 0; fi < loc.furniture.Count; fi++)
                    {
                        Furniture f = loc.furniture[fi];
                        if (f == null || f.furniture_type.Value == Furniture.rug)
                            continue;
                        Rectangle fbb = f.boundingBox.Value;
                        bool isSeat = false;
                        try { isSeat = f.GetSeatCapacity() > 0; } catch { }

                        bool directHit = fbb.Contains((int)tileCenter.X, (int)tileCenter.Y);
                        if (!directHit && isSeat)
                        {
                            try
                            {
                                // Furniture.GetSeatBounds() returns TILE coordinates!
                                Rectangle sbb = f.GetSeatBounds();
                                if (sbb.Width > 0 && sbb.Height > 0 && sbb.Contains(tile.X, tile.Y))
                                    directHit = true;
                            }
                            catch { }
                        }

                        // Tall sprite / backrest hit (1 tile above boundingBox for tall furniture, chairs/sofas/stools, or modded tall decor)
                        bool tallHit = !directHit &&
                            (isSeat || f is TV || f is StorageFurniture || f is FishTankFurniture || f is BedFurniture ||
                             f.furniture_type.Value == Furniture.lamp || f.furniture_type.Value == Furniture.fireplace ||
                             f.furniture_type.Value == Furniture.bookcase || f.furniture_type.Value == Furniture.dresser ||
                             f.furniture_type.Value == Furniture.table || f.furniture_type.Value == Furniture.longTable ||
                             f.furniture_type.Value == Furniture.other || f.furniture_type.Value == Furniture.decor ||
                             f.furniture_type.Value == Furniture.painting || f.furniture_type.Value == Furniture.window ||
                             f.furniture_type.Value == Furniture.sconce) &&
                            fbb.Contains((int)tileCenter.X, (int)(tileCenter.Y + 64f)) &&
                            (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who) || isSeat || f is TV || f is BedFurniture || f is StorageFurniture || f is FishTankFurniture);

                        if (!directHit && !tallHit)
                            continue;

                        // Bug #15: Avoid invoking checkForAction/performObjectDropInAction probes on distant furniture
                        bool interactive =
                            isSeat ||
                            (f is TV) ||
                            (f is BedFurniture) ||
                            (f is StorageFurniture) ||
                            (f is FishTankFurniture) ||
                            f.heldObject.Value != null ||
                            f.furniture_type.Value == Furniture.lamp ||
                            f.furniture_type.Value == Furniture.fireplace ||
                            f.furniture_type.Value == Furniture.chair ||
                            f.furniture_type.Value == Furniture.bench ||
                            f.furniture_type.Value == Furniture.couch ||
                            f.furniture_type.Value == Furniture.armchair ||
                            f.furniture_type.Value == Furniture.dresser ||
                            f.furniture_type.Value == Furniture.bookcase ||
                            f.furniture_type.Value == Furniture.table ||
                            f.furniture_type.Value == Furniture.longTable ||
                            f.furniture_type.Value == Furniture.other ||
                            f.furniture_type.Value == Furniture.decor ||
                            f.furniture_type.Value == Furniture.painting ||
                            f.furniture_type.Value == Furniture.window ||
                            f.furniture_type.Value == Furniture.sconce ||
                            (f.GetType().Assembly != typeof(Game1).Assembly) ||
                            (chebDist <= 1 && (SafeCheckForActionProbe(f, who) ||
                                               (who.ActiveObject != null && SafeDropInProbe(f, who.ActiveObject, who))));
                        if (interactive)
                        {
                            hitFurn = f;
                            break;
                        }
                    }

                    if (hitFurn != null)
                    {
                        bool hitIsSeat = false;
                        try { hitIsSeat = hitFurn.GetSeatCapacity() > 0; } catch { }
                        Point bestTile = FindClosestRectTile(hitFurn.boundingBox.Value, who.TilePoint);
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.AllowSameTile = (hitFurn is BedFurniture || hitIsSeat ||
                                                hitFurn.furniture_type.Value == Furniture.chair ||
                                                hitFurn.furniture_type.Value == Furniture.bench ||
                                                hitFurn.furniture_type.Value == Furniture.couch ||
                                                hitFurn.furniture_type.Value == Furniture.armchair);
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = bestTile;
                        return intent;
                    }
                }
            }
            catch { }

            // 5. TerrainFeatures (Trees, FruitTrees, Tent, HoeDirt crops, Grass, and modded actionable TerrainFeatures)
            if (loc.terrainFeatures != null && loc.terrainFeatures.TryGetValue(tv, out TerrainFeature tf) && tf != null)
            {
                if (tf is Tent)
                {
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = false;
                    return intent;
                }

                if (tf is Tree tree)
                {
                    // Stop immediately while the tree is already falling (prevents 2-3 wasted air swings!)
                    if (tree.falling.Value)
                        return intent;

                    // Bug #14: Respect held Tapper / Heavy Tapper / Tree Fertilizer / modded tree attachments
                    // so Tap-to-Move NEVER auto-switches to Axe and chops a tree the player is tapping or fertilizing!
                    if (who.ActiveObject != null)
                    {
                        string heldQid = who.ActiveObject.QualifiedItemId ?? string.Empty;
                        bool isTreeFertilizer = heldQid == "(O)805";
                        bool isTapper = heldQid == "(BC)105" || heldQid == "(BC)264" ||
                                        who.ActiveObject.HasContextTag("tapper_item") ||
                                        (who.ActiveObject.bigCraftable.Value &&
                                         who.ActiveObject.Name != null &&
                                         who.ActiveObject.Name.IndexOf("Tapper", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (isTreeFertilizer)
                        {
                            if (!tree.fertilized.Value && !tree.stump.Value && tree.growthStage.Value < 5)
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = true;
                            }
                            return intent;
                        }
                        if (isTapper)
                        {
                            if (!tree.tapped.Value && !tree.stump.Value && tree.growthStage.Value >= 5)
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = true;
                            }
                            return intent;
                        }
                    }

                    // Protect tapped trees from accidental Tap-to-Move chopping!
                    if (tree.tapped.Value)
                        return intent;

                    // Newly planted tree seed (stage 0): only dig up if player is already holding Axe/Pickaxe/Hoe (1 swing, no auto-repeat)
                    if (tree.growthStage.Value == 0)
                    {
                        if (who.CurrentTool is Axe || who.CurrentTool is Pickaxe || who.CurrentTool is Hoe)
                        {
                            intent.Kind = TileActionKind.UseTool;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = true;
                            intent.Repeatable = false;
                        }
                        return intent;
                    }

                    int axeSlot = autoTool ? FindToolSlot<Axe>(who) : (who.CurrentTool is Axe ? who.CurrentToolIndex : -1);
                    if (axeSlot >= 0)
                    {
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        // Mobile behavior: NO auto-chop loop on single tap; press-and-hold on tree chops continuously!
                        intent.Repeatable = false;
                        intent.PreferredToolSlot = autoTool ? axeSlot : -1;
                        return intent;
                    }

                    // No Axe available: shake mature tree if it has a seed/item instead of whiffing wrong tools
                    if (!tree.stump.Value && tree.growthStage.Value >= 5)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                    }
                    return intent;
                }

                if (tf is FruitTree ft)
                {
                    if (ft.fruit.Count > 0)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        return intent;
                    }
                    // Protect prized Fruit Trees from accidental chopping: only swing 1x if player explicitly holds an Axe
                    if (who.CurrentTool is Axe)
                    {
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.Repeatable = false;
                    }
                    return intent;
                }

                if (tf is HoeDirt hd)
                {
                    if (hd.crop != null)
                    {
                        if (hd.readyForHarvest())
                        {
                            bool scytheHarvest = hd.crop.GetHarvestMethod() == HarvestMethod.Scythe;
                            if (scytheHarvest)
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.StopAdjacent = true;
                                intent.AllowSameTile = true;
                                if (autoTool)
                                    intent.PreferredToolSlot = FindScytheOrWeaponSlot(who);
                            }
                            else
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.AllowSameTile = true;
                            }
                            return intent;
                        }

                        // Wild Ginger (forageCrop) requires Hoe to dig up — never switch to WateringCan!
                        if (hd.crop.forageCrop.Value)
                        {
                            int hoeSlot = autoTool ? FindToolSlot<Hoe>(who) : (who.CurrentTool is Hoe ? who.CurrentToolIndex : -1);
                            if (hoeSlot >= 0)
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = true;
                                intent.PreferredToolSlot = autoTool ? hoeSlot : -1;
                                return intent;
                            }
                            return intent;
                        }

                        // Bug #49: Use Stardew 1.6 HoeDirt.CanApplyFertilizer() so Speed-Gro & Retaining Soil can be applied
                        // to sprouted crops (currentPhase > 0), not just day-1 seeds!
                        if (!hd.crop.dead.Value && who.ActiveObject != null &&
                            who.ActiveObject.Category == SObject.fertilizerCategory &&
                            SafeCanApplyFertilizer(hd, who.ActiveObject.QualifiedItemId))
                        {
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.AllowSameTile = true;
                            return intent;
                        }

                        // Bug #49: Explicitly holding Pickaxe over a non-harvestable planted crop -> uproot that tile (1 controlled swing)
                        if (who.CurrentTool is Pickaxe)
                        {
                            intent.Kind = TileActionKind.UseTool;
                            intent.StopAdjacent = true;
                            intent.AllowSameTile = false;
                            intent.Repeatable = false;
                            intent.PreferredToolSlot = -1;
                            return intent;
                        }

                        // Unwatered growing crop -> WateringCan
                        if (hd.state.Value == 0 && !hd.crop.dead.Value)
                        {
                            int wc = autoTool ? FindToolSlot<WateringCan>(who) : -1;
                            if (wc >= 0 || who.CurrentTool is WateringCan)
                            {
                                intent.Kind = TileActionKind.UseTool;
                                intent.StopAdjacent = true;
                                intent.AllowSameTile = true;
                                intent.PreferredToolSlot = wc;
                                return intent;
                            }
                        }

                        if (hd.crop.dead.Value)
                        {
                            intent.Kind = TileActionKind.UseTool;
                            intent.StopAdjacent = true;
                            intent.AllowSameTile = true;
                            if (autoTool)
                                intent.PreferredToolSlot = FindScytheOrWeaponSlot(who);
                            return intent;
                        }
                    }
                    else if (who.ActiveObject != null && (who.ActiveObject.Category == SObject.SeedsCategory || who.ActiveObject.Category == SObject.fertilizerCategory))
                    {
                        // Holding seeds or fertilizer over empty tilled soil -> plant/fertilize
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.AllowSameTile = true;
                        return intent;
                    }
                    else if (who.CurrentTool is WateringCan && hd.state.Value == 0)
                    {
                        // Explicitly holding WateringCan over empty dry tilled soil -> water that exact tile
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.AllowSameTile = true;
                        intent.PreferredToolSlot = -1;
                        return intent;
                    }
                    else if (who.CurrentTool is Pickaxe)
                    {
                        // Explicitly holding Pickaxe over empty tilled soil -> un-till that exact tile (never auto-switches!)
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.AllowSameTile = false;
                        intent.PreferredToolSlot = -1;
                        return intent;
                    }
                }

                if (tf is Grass)
                {
                    // Walk through grass normally unless player is already holding Scythe
                    if (who.CurrentTool is MeleeWeapon mw && mw.isScythe())
                    {
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.AllowSameTile = true;
                        return intent;
                    }
                }

                // Generic modded or vanilla actionable TerrainFeature (custom interactables / mod crops / structures)
                if (SafeTerrainActionable(tf))
                {
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = false;
                    intent.AllowSameTile = tf.isPassable(who);
                    return intent;
                }
            }

            // 6. LargeTerrainFeatures: Bushes (ripe berries, tea saplings, walnut bushes, actionable modded bushes)
            //    and ANY modded actionable LargeTerrainFeature!
            if (loc.largeTerrainFeatures != null)
            {
                for (int li = 0; li < loc.largeTerrainFeatures.Count; li++)
                {
                    LargeTerrainFeature ltf = loc.largeTerrainFeatures[li];
                    if (ltf == null) continue;
                    Rectangle lbb = ltf.getBoundingBox();
                    bool hitLtf = lbb.Contains((int)tileCenter.X, (int)tileCenter.Y) ||
                                  (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who) && lbb.Contains((int)tileCenter.X, (int)(tileCenter.Y + 64f)));
                    if (!hitLtf) continue;

                    if (ltf is Bush bush)
                    {
                        if (bush.inBloom() || SafeTerrainActionable(bush))
                        {
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = false;
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = FindClosestRectTile(lbb, who.TilePoint);
                            return intent;
                        }
                    }
                    else if (SafeTerrainActionable(ltf))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = FindClosestRectTile(lbb, who.TilePoint);
                        return intent;
                    }
                }
            }

            // 7. Shimmering Ore Pan Spot -> auto-select Pan, or Water tile -> FishingRod / refill WateringCan
            try
            {
                Point panPt = loc.orePanPoint.Value;
                if (panPt != Point.Zero && Math.Max(Math.Abs(panPt.X - tile.X), Math.Abs(panPt.Y - tile.Y)) <= 1)
                {
                    int panSlot = autoTool ? FindToolSlot<Pan>(who) : (who.CurrentTool is Pan ? who.CurrentToolIndex : -1);
                    if (panSlot >= 0)
                    {
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.PreferredToolSlot = panSlot;
                        return intent;
                    }
                }

                if (loc.isWaterTile(tile.X, tile.Y))
                {
                    if (who.ActiveObject is CrabPot)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return intent;
                    }
                    if (who.CurrentTool is FishingRod)
                    {
                        // Do NOT auto-fire a 0%-power stub cast on short tap/arrival!
                        // Press-and-hold on water starts instant FishingRod charging in MobileControlsEngine;
                        // tapping distant water walks neatly to the shoreline ready to hold-charge.
                        intent.Kind = TileActionKind.None;
                        intent.StopAdjacent = true;
                        return intent;
                    }
                    if (autoTool)
                    {
                        int wcSlot = FindToolSlot<WateringCan>(who);
                        if (wcSlot >= 0 && who.Items[wcSlot] is WateringCan wc && wc.WaterLeft < wc.waterCanMax)
                        {
                            intent.Kind = TileActionKind.UseTool;
                            intent.StopAdjacent = true;
                            intent.PreferredToolSlot = wcSlot;
                            return intent;
                        }
                    }
                }
            }
            catch { }

            // 8. Building / Action tile (Mailboxes + floating letter envelope, Farm Buildings, Doors, Fridge, TV, Bed, Calendar, Shipping Bin, Shop Counters)
            try
            {
                // 8a-0. Universal Minecarts, Ginger Island Parrot Express / Walnut Perches, and Vanilla 1.6 Hardcoded Tile-Index Actions!
                if (TryResolveMinecartOrLocationTileAction(loc, tile, who, ref intent))
                    return intent;

                // 8a. Farm main mailbox (Stardew 1.6 stores Farmhouse & Cabins as Buildings — Mailbox is NOT in map "Action" property!)
                // Also match 1 tile ABOVE the mailbox so tapping the bobbing white letter envelope opens the mail!
                if (loc is Farm farm)
                {
                    Point mainMb = farm.GetMainMailboxPosition();
                    if (mainMb.X >= 0 && mainMb.Y >= 0 &&
                        ((tile.X == mainMb.X && tile.Y == mainMb.Y) || (tile.X == mainMb.X && tile.Y == mainMb.Y - 1)))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = mainMb;
                        return intent;
                    }
                }

                // 8b. All Stardew 1.6 Buildings (Farmhouse, Cabin, Coop, Barn, Shed, Greenhouse, Mailbox, ShippingBin, PetBowl, FishPond, Mill, Silo, Well, Obelisks, GoldClock, JunimoHut, animal doors)
                if (loc.buildings != null)
                {
                    for (int i = 0; i < loc.buildings.Count; i++)
                    {
                        var b = loc.buildings[i];
                        if (b == null) continue;

                        Point bMb = b.getMailboxPosition();
                        if (bMb.X >= 0 && bMb.Y >= 0 &&
                            ((tile.X == bMb.X && tile.Y == bMb.Y) || (tile.X == bMb.X && tile.Y == bMb.Y - 1)))
                        {
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = true;
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = bMb;
                            return intent;
                        }

                        // Building human doors (Farmhouse, Cabin, Coop, Barn, Shed, Greenhouse, Slime Hutch) are entered
                        // via Building.doAction (loc.checkAction), NOT walk-in loc.warps! Match both door tile AND 1 tile above (tall door sprite).
                        if (b.HasIndoors())
                        {
                            Point humanDoor = b.getPointForHumanDoor();
                            if (humanDoor.X >= 0 && humanDoor.Y >= 0 &&
                                ((tile.X == humanDoor.X && tile.Y == humanDoor.Y) ||
                                 (tile.X == humanDoor.X && tile.Y == humanDoor.Y - 1)))
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = true;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = humanDoor;
                                return intent;
                            }
                        }

                        // ShippingBin overrides doAction() WITHOUT overriding isActionableTile()!
                        if (b is ShippingBin sb && sb.daysOfConstructionLeft.Value <= 0)
                        {
                            int sx = sb.tileX.Value;
                            int sy = sb.tileY.Value;
                            int sw = Math.Max(1, sb.tilesWide.Value);
                            int sh = Math.Max(1, sb.tilesHigh.Value);
                            bool hitBase = tile.X >= sx && tile.X < sx + sw && tile.Y >= sy && tile.Y < sy + sh;
                            bool hitLid  = tile.X >= sx && tile.X < sx + sw && tile.Y == sy - 1;
                            if (hitBase || hitLid)
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = false;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = FindClosestBuildingTile(sb, who.TilePoint);
                                return intent;
                            }
                        }

                        // FishPond overrides doAction() without overriding isActionableTile()!
                        if (b is FishPond fp && fp.daysOfConstructionLeft.Value <= 0)
                        {
                            bool hitPond = fp.occupiesTile(tv) ||
                                (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who) && fp.occupiesTile(new Vector2(tile.X, tile.Y + 1)));
                            if (hitPond)
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = false;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = FindClosestBuildingTile(fp, who.TilePoint);
                                return intent;
                            }
                        }

                        // JunimoHut overrides doAction() without overriding isActionableTile()!
                        if (b is JunimoHut jh && jh.daysOfConstructionLeft.Value <= 0 && jh.occupiesTile(tv))
                        {
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = false;
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = FindClosestBuildingTile(jh, who.TilePoint);
                            return intent;
                        }

                        // PetBowl: auto-fill with WateringCan if dry, otherwise show pet name via doAction!
                        if (b is PetBowl pb && pb.daysOfConstructionLeft.Value <= 0 && pb.occupiesTile(tv))
                        {
                            Point pbTile = FindClosestBuildingTile(pb, who.TilePoint);
                            if (!pb.watered.Value)
                            {
                                int wcSlot = autoTool ? FindToolSlot<WateringCan>(who) : (who.CurrentTool is WateringCan ? who.CurrentToolIndex : -1);
                                if (wcSlot >= 0 && who.Items[wcSlot] is WateringCan wc && wc.WaterLeft > 0)
                                {
                                    intent.Kind = TileActionKind.UseTool;
                                    intent.StopAdjacent = true;
                                    intent.PreferCardinal = true;
                                    intent.PreferredToolSlot = autoTool ? wcSlot : -1;
                                    intent.HasResolvedTile = true;
                                    intent.ResolvedTile = pbTile;
                                    return intent;
                                }
                            }
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = false;
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = pbTile;
                            return intent;
                        }

                        // Well / WaterSource building -> auto-refill WateringCan when not full!
                        if (b.daysOfConstructionLeft.Value <= 0 && b.occupiesTile(tv))
                        {
                            string waterSrc = null;
                            if (b.doesTileHaveProperty(tile.X, tile.Y, "WaterSource", "Buildings", ref waterSrc))
                            {
                                int wcSlot = autoTool ? FindToolSlot<WateringCan>(who) : (who.CurrentTool is WateringCan ? who.CurrentToolIndex : -1);
                                if (wcSlot >= 0 && who.Items[wcSlot] is WateringCan wc && wc.WaterLeft < wc.waterCanMax)
                                {
                                    intent.Kind = TileActionKind.UseTool;
                                    intent.StopAdjacent = true;
                                    intent.PreferCardinal = true;
                                    intent.PreferredToolSlot = autoTool ? wcSlot : -1;
                                    return intent;
                                }
                            }
                        }

                        if (b.isActionableTile(tile.X, tile.Y, who))
                        {
                            intent.Kind = TileActionKind.Interact;
                            intent.StopAdjacent = true;
                            intent.PreferCardinal = true;
                            return intent;
                        }

                        // Tapping any tile of a non-indoors actionable building (Silo, Mill, Obelisk, Gold Clock, etc.):
                        if (b.daysOfConstructionLeft.Value <= 0 && !b.HasIndoors() && b.occupiesTile(tv))
                        {
                            BuildingData bData = b.GetData();
                            if (bData?.ActionTiles != null && bData.ActionTiles.Count > 0)
                            {
                                Point bestAct = Point.Zero;
                                int bestDist = int.MaxValue;
                                bool foundAct = false;
                                for (int ai = 0; ai < bData.ActionTiles.Count; ai++)
                                {
                                    var at = bData.ActionTiles[ai];
                                    if (at == null || string.IsNullOrEmpty(at.Action)) continue;
                                    int ax = b.tileX.Value + at.Tile.X;
                                    int ay = b.tileY.Value + at.Tile.Y;
                                    int d = Math.Abs(ax - who.TilePoint.X) + Math.Abs(ay - who.TilePoint.Y);
                                    if (d < bestDist)
                                    {
                                        bestDist = d;
                                        bestAct = new Point(ax, ay);
                                        foundAct = true;
                                    }
                                }
                                if (foundAct)
                                {
                                    intent.Kind = TileActionKind.Interact;
                                    intent.StopAdjacent = true;
                                    intent.PreferCardinal = false;
                                    intent.HasResolvedTile = true;
                                    intent.ResolvedTile = bestAct;
                                    return intent;
                                }
                            }
                        }
                    }
                }

                // 8b-2. Interior Doors (bedroom/room doors inside villager houses, Farmhouse, SVE/modded interiors)
                if (loc.interiorDoors != null)
                {
                    if (loc.interiorDoors.ContainsKey(tile))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        return intent;
                    }
                    Point doorBelow = new Point(tile.X, tile.Y + 1);
                    if (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who) && loc.interiorDoors.ContainsKey(doorBelow))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = doorBelow;
                        return intent;
                    }
                }

                // 8b-3. Kitchen Fridge (FarmHouse, IslandFarmHouse, modded kitchens — match both base & upper door tile!)
                Point? fridgePos = loc.GetFridgePosition();
                if (fridgePos.HasValue)
                {
                    Point fp = fridgePos.Value;
                    if ((tile.X == fp.X && tile.Y == fp.Y) || (tile.X == fp.X && tile.Y == fp.Y - 1))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = fp;
                        return intent;
                    }
                }

                string actionProp = loc.doesTileHaveProperty(tile.X, tile.Y, "Action", "Buildings");
                if (string.IsNullOrEmpty(actionProp))
                    actionProp = loc.doesTileHaveProperty(tile.X, tile.Y, "Action", "Back");
                if (!string.IsNullOrEmpty(actionProp))
                {
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = true;
                    return intent;
                }

                // Tapping the upper half of a 2-tile-tall Town/Shop/House door (or Mailbox):
                // resolve cleanly to the bottom Action tile (tile.X, tile.Y + 1) when tapped tile itself is blocked wall/doorframe!
                if (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who))
                {
                    string belowAction = loc.doesTileHaveProperty(tile.X, tile.Y + 1, "Action", "Buildings");
                    if (!string.IsNullOrEmpty(belowAction) &&
                        (belowAction.StartsWith("LockedDoorWarp", StringComparison.OrdinalIgnoreCase) ||
                         belowAction.StartsWith("Door", StringComparison.OrdinalIgnoreCase) ||
                         belowAction.StartsWith("Warp", StringComparison.OrdinalIgnoreCase) ||
                         belowAction.StartsWith("Enter", StringComparison.OrdinalIgnoreCase) ||
                         belowAction.StartsWith("Mailbox", StringComparison.OrdinalIgnoreCase) ||
                         belowAction.StartsWith("Mine", StringComparison.OrdinalIgnoreCase)))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        return intent;
                    }
                }

                // 8b-4. Universal Stardew 1.6 & Modded GameLocation.isActionableTile check (side-effect-safe!)
                // Catches custom modded locations (SVE, Ridgeside, East Scarp, Polyamory Sweet, etc.) automatically!
                if (SafeIsActionableTile(loc, tile.X, tile.Y, who))
                {
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = false;
                    intent.AllowSameTile = PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who);
                    return intent;
                }
            }
            catch { }

            // 8c. Tapping the vertical trunk 1 tile ABOVE a mature standing tree's base (tile.X, tile.Y + 1):
            // resolve cleanly to the tree base so players can tap or hold the trunk directly without walking behind the tree!
            try
            {
                Vector2 belowTv = new Vector2(tile.X, tile.Y + 1);
                if (loc.terrainFeatures != null &&
                    loc.terrainFeatures.TryGetValue(belowTv, out TerrainFeature belowTf) &&
                    belowTf is Tree tallTree &&
                    tallTree.growthStage.Value >= 5 &&
                    !tallTree.stump.Value &&
                    !tallTree.falling.Value &&
                    !tallTree.tapped.Value)
                {
                    int axeSlot = autoTool ? FindToolSlot<Axe>(who) : (who.CurrentTool is Axe ? who.CurrentToolIndex : -1);
                    if (axeSlot >= 0)
                    {
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        // Mobile behavior: NO auto-chop on single tap; press-and-hold chops continuously!
                        intent.Repeatable = false;
                        intent.PreferredToolSlot = autoTool ? axeSlot : -1;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        return intent;
                    }
                }
            }
            catch { }

            // 8d. MineShaft / Skull Cavern Ladders (173), Shafts/Holes (174), Exit Ladder (115), Elevator (112), Coal Carts (194), Shrine (284), 1.6 Calico Statues (315..317)
            if (loc is MineShaft)
            {
                try
                {
                    int mIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "mine");
                    if (mIdx == 173 || mIdx == 174 || mIdx == 112 || mIdx == 115 || mIdx == 194 || mIdx == 284 || (mIdx >= 315 && mIdx <= 317))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = (mIdx == 112 || mIdx == 115);
                        intent.AllowSameTile = (mIdx == 173 || mIdx == 174);
                        return intent;
                    }
                    int belowIdx = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "mine");
                    if (belowIdx == 112 || belowIdx == 115 || belowIdx == 194 || belowIdx == 284 || (belowIdx >= 315 && belowIdx <= 317))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = (belowIdx == 112 || belowIdx == 115);
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        return intent;
                    }
                }
                catch { }
            }

            // 9. Explicit manual Hoe on empty diggable dirt (Mobile behavior):
            // ONLY triggers when the player is ALREADY holding a Hoe — NEVER auto-switches to Hoe when holding anything else!
            // Tapping non-diggable ground (paths, grass, buildings, indoors) or warp tiles still walks/warps normally.
            try
            {
                if (who.CurrentTool is Hoe &&
                    tile != who.TilePoint &&
                    !loc.isWaterTile(tile.X, tile.Y) &&
                    (loc.objects == null || !loc.objects.ContainsKey(tv)) &&
                    (loc.terrainFeatures == null || !loc.terrainFeatures.ContainsKey(tv)) &&
                    loc.doesTileHaveProperty(tile.X, tile.Y, "Diggable", "Back") != null &&
                    PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who))
                {
                    bool isWarp = false;
                    if (loc.warps != null)
                    {
                        for (int wi = 0; wi < loc.warps.Count; wi++)
                        {
                            Warp w = loc.warps[wi];
                            if (w != null && !w.npcOnly.Value && w.X == tile.X && w.Y == tile.Y)
                            {
                                isWarp = true;
                                break;
                            }
                        }
                    }
                    if (!isWarp)
                    {
                        intent.Kind = TileActionKind.UseTool;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.AllowSameTile = false;
                        intent.Repeatable = false;
                        intent.PreferredToolSlot = -1;
                        return intent;
                    }
                }
            }
            catch { }

            return intent;
        }

        private static bool IsMinecartTileAt(GameLocation loc, int tx, int ty)
        {
            if (loc == null) return false;
            try
            {
                string act = loc.doesTileHaveProperty(tx, ty, "Action", "Buildings");
                if (!string.IsNullOrEmpty(act) &&
                    (act.StartsWith("MinecartTransport", StringComparison.OrdinalIgnoreCase) ||
                     act.StartsWith("Minecart", StringComparison.OrdinalIgnoreCase)) &&
                    !act.StartsWith("MinecartGame", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // BusStop & Mountain (Quarry) check "outdoors" tilesheet indices 958, 1080, 1081 in checkAction!
                int outIdx = loc.getTileIndexAt(tx, ty, "Buildings", "outdoors");
                if (outIdx == 958 || outIdx == 1080 || outIdx == 1081)
                    return true;

                // Town (Blacksmith) checks "Landscape" tilesheet indices 958, 1080, 1081 in Town.checkAction!
                int landIdx = loc.getTileIndexAt(tx, ty, "Buildings", "Landscape");
                if (landIdx == 958 || landIdx == 1080 || landIdx == 1081)
                    return true;

                // Fallback for custom/recolored maps whose outdoor sheet id contains "outdoors" or "landscape" with different casing
                var bLayer = loc.Map?.GetLayer("Buildings");
                if (bLayer != null && tx >= 0 && ty >= 0 && tx < bLayer.LayerWidth && ty < bLayer.LayerHeight)
                {
                    var t = bLayer.Tiles[tx, ty];
                    if (t != null && (t.TileIndex == 958 || t.TileIndex == 1080 || t.TileIndex == 1081))
                    {
                        string sheetId = t.TileSheet?.Id ?? "";
                        if (sheetId.IndexOf("outdoors", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            sheetId.IndexOf("landscape", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool HasAnyWalkableNeighbor8(GameLocation loc, int gx, int gy, Farmer who)
        {
            Point pTile = who != null ? who.TilePoint : Point.Zero;
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = gx + dx;
                    int ny = gy + dy;
                    if ((who != null && nx == pTile.X && ny == pTile.Y) || PathFinder.IsTileWalkable(loc, nx, ny, who))
                        return true;
                }
            }
            return false;
        }

        private static Point ResolveAccessibleMinecartTile(GameLocation loc, Point mcTile, Farmer who)
        {
            Point pTile = who != null ? who.TilePoint : mcTile;
            // Minecarts are often 2 tiles wide (1080 + 1081) tucked into rock alcoves where one half has 0 walkable neighbors.
            // Pick the Minecart tile in [mcTile.X - 1 .. mcTile.X + 1] that has a walkable neighbor and is closest to the player!
            Point best = mcTile;
            bool bestReachable = HasAnyWalkableNeighbor8(loc, mcTile.X, mcTile.Y, who);
            int bestDist = Math.Abs(mcTile.X - pTile.X) + Math.Abs(mcTile.Y - pTile.Y);

            for (int dx = -1; dx <= 1; dx += 2)
            {
                int cx = mcTile.X + dx;
                int cy = mcTile.Y;
                if (!IsMinecartTileAt(loc, cx, cy))
                    continue;
                bool reach = HasAnyWalkableNeighbor8(loc, cx, cy, who);
                int dist = Math.Abs(cx - pTile.X) + Math.Abs(cy - pTile.Y);
                if ((reach && !bestReachable) || (reach == bestReachable && dist < bestDist))
                {
                    best = new Point(cx, cy);
                    bestReachable = reach;
                    bestDist = dist;
                }
            }
            return best;
        }

        private static bool TryResolveMinecartOrLocationTileAction(GameLocation loc, Point tile, Farmer who, ref TileIntent intent)
        {
            if (loc == null || who == null) return false;
            try
            {
                // 1. Minecart on tapped tile OR 1 tile below (when player taps the upper coal/rim Front-layer sprite of a Minecart!)
                Point? hitMinecart = null;
                if (IsMinecartTileAt(loc, tile.X, tile.Y))
                    hitMinecart = tile;
                else if (!PathFinder.IsTileWalkable(loc, tile.X, tile.Y, who) && IsMinecartTileAt(loc, tile.X, tile.Y + 1))
                    hitMinecart = new Point(tile.X, tile.Y + 1);
                else if (IsMinecartTileAt(loc, tile.X, tile.Y + 1))
                {
                    var frontLayer = loc.Map?.GetLayer("Front");
                    if (frontLayer != null && tile.X >= 0 && tile.Y >= 0 && tile.X < frontLayer.LayerWidth && tile.Y < frontLayer.LayerHeight &&
                        frontLayer.Tiles[tile.X, tile.Y] != null)
                        hitMinecart = new Point(tile.X, tile.Y + 1);
                }

                if (hitMinecart.HasValue)
                {
                    Point resolvedMc = ResolveAccessibleMinecartTile(loc, hitMinecart.Value, who);
                    intent.Kind = TileActionKind.Interact;
                    intent.StopAdjacent = true;
                    intent.PreferCardinal = false; // Minecart works from all 8 adjacent tiles (including diagonal alcoves!)
                    intent.HasResolvedTile = true;
                    intent.ResolvedTile = resolvedMc;
                    return true;
                }

                // 2. Ginger Island Parrot Express (ParrotPlatform) & Golden Walnut Upgrade Perches
                if (loc is IslandLocation isl)
                {
                    Vector2 tv = new Vector2(tile.X, tile.Y);
                    if (isl.parrotPlatforms != null)
                    {
                        for (int i = 0; i < isl.parrotPlatforms.Count; i++)
                        {
                            ParrotPlatform pp = isl.parrotPlatforms[i];
                            if (pp != null && pp.OccupiesTile(tv))
                            {
                                // ParrotPlatform is 3x2 tiles and triggers automatically when stepping onto (baseX + 1, baseY + 1)
                                int px = (int)(pp.position.X / 64f) + 1;
                                int py = (int)(pp.position.Y / 64f) + 1;
                                intent.Kind = TileActionKind.None;
                                intent.StopAdjacent = false;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = new Point(px, py);
                                return true;
                            }
                        }
                    }
                    if (isl.parrotUpgradePerches != null)
                    {
                        foreach (ParrotUpgradePerch perch in isl.parrotUpgradePerches)
                        {
                            if (perch == null) continue;
                            Point pt = perch.tilePosition.Value;
                            if ((tile.X == pt.X && tile.Y == pt.Y) || (tile.X == pt.X && tile.Y == pt.Y - 1))
                            {
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = false;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = pt;
                                return true;
                            }
                        }
                    }
                }

                // 3. Hardcoded Vanilla 1.6 Location.checkAction tile indices (not stored in map "Action" properties!)
                if (loc is BusStop)
                {
                    int bIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "outdoors");
                    int bBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "outdoors");
                    if (bIdx == 1057 || bBelow == 1057) // Pam's Desert Bus Ticket Machine
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = (bIdx == 1057) ? tile : new Point(tile.X, tile.Y + 1);
                        return true;
                    }
                }
                else if (loc is CommunityCenter || string.Equals(loc.Name, "AbandonedJojaMart", StringComparison.Ordinal))
                {
                    int ccIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    if (ccIdx == 1799 || (ccIdx >= 1824 && ccIdx <= 1833)) // Golden Bundle Scrolls & Missing Bundle!
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is VolcanoDungeon)
                {
                    int vIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "dungeon");
                    if (vIdx == 77 || vIdx == 367) // Leave Volcano shortcut & Volcano Dwarf Shop!
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Sewer)
                {
                    int sIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "st");
                    int sBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "st");
                    if (sIdx == 21 || sIdx == 84 || sBelow == 21) // Sewer exit ladder & Krobus Shadow Shop!
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        if (sIdx != 21 && sIdx != 84 && sBelow == 21)
                        {
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        }
                        return true;
                    }
                }
                else if (loc is Beach)
                {
                    int bchIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "untitled tile sheet");
                    if (bchIdx == 284 || bchIdx == 496) // Tide-pool 300-wood bridge repair & Willy sign
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Woods)
                {
                    int wIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "untitled tile sheet");
                    int wBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "untitled tile sheet");
                    if (wIdx == 1140 || wBelow == 1140) // Old Master Cannoli statue
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        if (wIdx != 1140)
                        {
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        }
                        return true;
                    }
                }
                else if (loc is Railroad)
                {
                    int rIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "untitled tile sheet");
                    if (rIdx == 287) // Witch's Cave Dark Talisman barrier
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Desert)
                {
                    if (tile.Y == 24 && ((tile.X >= 41 && tile.X <= 42) || (tile.X >= 34 && tile.X <= 38))) // Desert Trader & Camel
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is BoatTunnel)
                {
                    if ((tile.X == 6 && tile.Y == 8) || (tile.X == 8 && tile.Y == 10)) // Willy's Boat Hull & Anchor repairs
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Farm farmLoc)
                {
                    // Grandpa's Shrine (check both shrine tile and 1 tile above statue)
                    Point shrine = farmLoc.GetGrandpaShrinePosition();
                    if (shrine.X >= 0 && shrine.Y >= 0 &&
                        ((tile.X == shrine.X && tile.Y == shrine.Y) || (tile.X == shrine.X && tile.Y == shrine.Y - 1)))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = shrine;
                        return true;
                    }
                }
                else if (loc is FarmHouse)
                {
                    int fhIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    int fhBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", null);
                    if (fhIdx == 173 || fhIdx == 2173 || fhBelow == 173 || fhBelow == 2173)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        if (fhIdx != 173 && fhIdx != 2173)
                        {
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        }
                        return true;
                    }
                }
                else if (loc is AnimalHouse)
                {
                    if (loc.doesTileHaveProperty(tile.X, tile.Y, "Trough", "Back") != null)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Forest forest)
                {
                    // Hat Mouse (901), Sewer Grate (1394), Wizard Tower / Forest special tiles (1972)
                    int fIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "outdoors");
                    int fBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "outdoors");
                    if (fIdx == 901 || fIdx == 1394 || fIdx == 1972 || fBelow == 901 || fBelow == 1394 || fBelow == 1972)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        if (fIdx != 901 && fIdx != 1394 && fIdx != 1972)
                        {
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        }
                        return true;
                    }
                    // Traveling Cart (Fri/Sun)
                    if (forest.travelingMerchantDay && forest.travelingMerchantBounds != null)
                    {
                        Vector2 tc = new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f);
                        for (int ti = 0; ti < forest.travelingMerchantBounds.Count; ti++)
                        {
                            Rectangle tb = forest.travelingMerchantBounds[ti];
                            if (tb.Contains((int)tc.X, (int)tc.Y))
                            {
                                Point cartTile = forest.GetTravelingMerchantCartTile();
                                intent.Kind = TileActionKind.Interact;
                                intent.StopAdjacent = true;
                                intent.PreferCardinal = false;
                                intent.HasResolvedTile = true;
                                intent.ResolvedTile = new Point(cartTile.X + 4, cartTile.Y + 1);
                                return true;
                            }
                        }
                    }
                }
                else if (loc is Town)
                {
                    // Trash cans, Pierre/Town signs, Special Orders / Calendar boards, Joja truck, Ice Cream Stand
                    int tIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    if (tIdx == 599 || tIdx == 620 || tIdx == 1080 || tIdx == 1913 || tIdx == 1914 ||
                        tIdx == 1935 || tIdx == 1945 || tIdx == 1946 || tIdx == 2000 || tIdx == 2032 || tIdx == 2270)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is AdventureGuild)
                {
                    int agIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    int agBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", null);
                    if (agIdx == 1291 || agIdx == 1306 || agIdx == 1355 ||
                        agBelow == 1291 || agBelow == 1306 || agBelow == 1355)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        if (agIdx != 1291 && agIdx != 1306 && agIdx != 1355)
                        {
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        }
                        return true;
                    }
                }
                else if (loc is LibraryMuseum museum)
                {
                    if (museum.museumPieces != null && museum.museumPieces.ContainsKey(new Vector2(tile.X, tile.Y)))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Caldera)
                {
                    // Volcano Forge (133, 156) & Caldera shortcut/shrine (123)
                    int cIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "untitled tile sheet");
                    int cBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "untitled tile sheet");
                    if (cIdx == 123 || cIdx == 133 || cIdx == 156 ||
                        cBelow == 123 || cBelow == 133 || cBelow == 156)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        if (cIdx != 123 && cIdx != 133 && cIdx != 156)
                        {
                            intent.HasResolvedTile = true;
                            intent.ResolvedTile = new Point(tile.X, tile.Y + 1);
                        }
                        return true;
                    }
                }
                else if (loc is IslandWest iw)
                {
                    // Island Farm Shipping Bin (2x1 base + lid row above)
                    Point sbp = iw.shippingBinPosition;
                    if (sbp.X >= 0 && sbp.Y >= 0 &&
                        tile.X >= sbp.X && tile.X <= sbp.X + 1 &&
                        (tile.Y == sbp.Y || tile.Y == sbp.Y - 1))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = new Point(Math.Clamp(who.TilePoint.X, sbp.X, sbp.X + 1), sbp.Y);
                        return true;
                    }
                    // Qi's Walnut Room door (1470 + upper tile)
                    int iwIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "untitled tile sheet");
                    int iwBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "untitled tile sheet");
                    if (iwIdx == 1470 || iwBelow == 1470)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = (iwIdx == 1470) ? tile : new Point(tile.X, tile.Y + 1);
                        return true;
                    }
                }
                else if (loc is IslandNorth)
                {
                    // Island Trader booth (2074 + upper half)
                    int inIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", "untitled tile sheet");
                    int inBelow = loc.getTileIndexAt(tile.X, tile.Y + 1, "Buildings", "untitled tile sheet");
                    if (inIdx == 2074 || inBelow == 2074)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        intent.HasResolvedTile = true;
                        intent.ResolvedTile = (inIdx == 2074) ? tile : new Point(tile.X, tile.Y + 1);
                        return true;
                    }
                }
                else if (loc is BeachNightMarket)
                {
                    int nmIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    if (nmIdx == 68 || nmIdx == 399 || nmIdx == 595 || nmIdx == 653 || nmIdx == 877 || nmIdx == 1285)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is DesertFestival)
                {
                    int dfIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    if (dfIdx == 792 || dfIdx == 796 || dfIdx == 1073)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is Submarine)
                {
                    int subIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    if (subIdx == 217)
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
                else if (loc is MermaidHouse)
                {
                    int mhIdx = loc.getTileIndexAt(tile.X, tile.Y, "Buildings", null);
                    if (mhIdx == 56) // Musical clamshells
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = false;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool HasFrontLayerTile(GameLocation loc, int tx, int ty)
        {
            try
            {
                var front = loc?.Map?.GetLayer("Front");
                if (front != null && tx >= 0 && ty >= 0 && tx < front.LayerWidth && ty < front.LayerHeight)
                    return front.Tiles[tx, ty] != null;
            }
            catch { }
            return false;
        }

        private static bool SafeIsObjectPassable(SObject obj)
        {
            if (obj == null) return true;
            try { return obj.isPassable(); }
            catch { return false; }
        }

        private static bool SafeHasMachineData(SObject obj)
        {
            if (obj == null) return false;
            try { return obj.GetMachineData() != null; }
            catch { return false; }
        }

        private static bool SafeCanApplyFertilizer(HoeDirt hd, string fertilizerQualifiedId)
        {
            if (hd == null || string.IsNullOrEmpty(fertilizerQualifiedId))
                return false;
            try { return hd.CanApplyFertilizer(fertilizerQualifiedId); }
            catch { return !hd.HasFertilizer(); }
        }

        private static bool IsModdedWoodResourceClump(ResourceClump rc)
        {
            if (rc == null) return false;
            try
            {
                string tex = rc.textureName?.Value;
                if (!string.IsNullOrEmpty(tex))
                {
                    if (tex.IndexOf("wood", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("stump", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("log", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("branch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("bamboo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tex.IndexOf("crop", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
                string tName = rc.GetType().Name;
                if (!string.IsNullOrEmpty(tName) &&
                    (tName.IndexOf("Tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tName.IndexOf("Stump", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tName.IndexOf("Log", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tName.IndexOf("Wood", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tName.IndexOf("Crop", StringComparison.OrdinalIgnoreCase) >= 0))
                    return true;
                if (rc.modData != null && rc.modData.Count() > 0)
                {
                    foreach (var kv in rc.modData.Pairs)
                    {
                        if (kv.Key != null && kv.Key.IndexOf("Tool", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            kv.Value != null && kv.Value.IndexOf("Axe", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            kv.Value.IndexOf("Pick", StringComparison.OrdinalIgnoreCase) < 0)
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool SafeIsObjectActionable(SObject obj, Farmer who)
        {
            if (obj == null || who == null) return false;
            try { return obj.isActionable(who); }
            catch { return false; }
        }

        private static bool SafeCheckForActionProbe(SObject obj, Farmer who)
        {
            if (obj == null || who == null) return false;
            try { return obj.checkForAction(who, justCheckingForActivity: true); }
            catch { return false; }
        }

        private static bool SafeDropInProbe(SObject target, Item dropIn, Farmer who)
        {
            if (target == null || dropIn == null || who == null) return false;
            try { return target.performObjectDropInAction(dropIn, probe: true, who); }
            catch { return false; }
        }

        private static bool SafeTerrainActionable(TerrainFeature tf)
        {
            if (tf == null) return false;
            try { return tf.isActionable(); }
            catch { return false; }
        }

        private static bool SafeIsActionableTile(GameLocation loc, int tx, int ty, Farmer who)
        {
            if (loc == null || who == null) return false;
            // Save & restore cursor globals mutated by GameLocation.isActionableTile so cursor stays hidden!
            float prevAlpha = Game1.mouseCursorTransparency;
            int prevCursor = Game1.mouseCursor;
            bool prevAction = Game1.isActionAtCurrentCursorTile;
            try
            {
                return loc.isActionableTile(tx, ty, who);
            }
            catch { return false; }
            finally
            {
                Game1.mouseCursorTransparency = prevAlpha;
                Game1.mouseCursor = prevCursor;
                Game1.isActionAtCurrentCursorTile = prevAction;
            }
        }

        /// <summary>
        /// Finds placed Furniture at a world pixel coordinate (including tall sprites/backrests & optional rugs).
        /// Used by MobileControlsEngine for direct furniture pickup & tabletop interaction.
        /// </summary>
        public static Furniture FindFurnitureAtWorld(GameLocation loc, Vector2 worldPos, bool includeRugs)
        {
            if (loc?.furniture == null || loc.furniture.Count == 0)
                return null;
            Furniture rugFallback = null;
            try
            {
                int wx = (int)worldPos.X;
                int wy = (int)worldPos.Y;
                int tx = (int)Math.Floor(worldPos.X / 64f);
                int ty = (int)Math.Floor(worldPos.Y / 64f);
                // Scan in reverse so top-most / most recently placed furniture wins over rugs beneath it
                for (int i = loc.furniture.Count - 1; i >= 0; i--)
                {
                    Furniture f = loc.furniture[i];
                    if (f == null) continue;
                    bool isRug = f.furniture_type.Value == Furniture.rug;
                    if (isRug && !includeRugs) continue;

                    Rectangle bb = f.boundingBox.Value;
                    bool hit = bb.Contains(wx, wy);
                    if (!hit && !isRug)
                    {
                        try
                        {
                            if (f.GetSeatCapacity() > 0)
                            {
                                // Furniture.GetSeatBounds() is in TILE coordinates!
                                Rectangle sb = f.GetSeatBounds();
                                if (sb.Width > 0 && sb.Height > 0 && sb.Contains(tx, ty))
                                    hit = true;
                            }
                        }
                        catch { }
                    }
                    // Also check visual upper half of tall furniture / wall decor
                    if (!hit && !isRug && bb.Contains(wx, wy + 64))
                        hit = true;

                    if (!hit) continue;
                    if (isRug)
                    {
                        if (rugFallback == null) rugFallback = f;
                    }
                    else
                    {
                        return f;
                    }
                }
            }
            catch { }
            return rugFallback;
        }

        private static Point FindClosestBuildingTile(Building b, Point fromTile)
        {
            int bx = b.tileX.Value;
            int by = b.tileY.Value;
            int bw = Math.Max(1, b.tilesWide.Value);
            int bh = Math.Max(1, b.tilesHigh.Value);
            int bestX = Math.Clamp(fromTile.X, bx, bx + bw - 1);
            int bestY = Math.Clamp(fromTile.Y, by, by + bh - 1);
            return new Point(bestX, bestY);
        }

        private static Point FindClosestRectTile(Rectangle worldRect, Point fromTile)
        {
            int minX = worldRect.Left / 64;
            int minY = worldRect.Top / 64;
            int maxX = Math.Max(minX, (worldRect.Right - 1) / 64);
            int maxY = Math.Max(minY, (worldRect.Bottom - 1) / 64);
            return new Point(Math.Clamp(fromTile.X, minX, maxX), Math.Clamp(fromTile.Y, minY, maxY));
        }

        private static Point FindClosestTileInTileRect(Rectangle tileRect, Point fromTile)
        {
            int minX = tileRect.Left;
            int minY = tileRect.Top;
            int maxX = Math.Max(minX, tileRect.Right - 1);
            int maxY = Math.Max(minY, tileRect.Bottom - 1);
            return new Point(Math.Clamp(fromTile.X, minX, maxX), Math.Clamp(fromTile.Y, minY, maxY));
        }

        /// <summary>
        /// Mobile-style press-and-hold mining / chopping / clearing target detector.
        /// Lets the player hold their finger on any rock, ore node, boulder, stump, tree, twig, weed,
        /// mine barrel, monster, or artifact spot to continuously swing until broken or finger is lifted!
        /// Intentionally does NOT auto-hoe empty dirt or auto-unhoe tilled soil.
        /// </summary>
        public static TileIntent InspectHoldToolTarget(GameLocation loc, Point tile, Farmer who, bool autoTool)
        {
            TileIntent intent = InspectTile(loc, tile, who, autoTool);
            if (intent.Kind == TileActionKind.UseTool)
                return intent;

            return new TileIntent { Kind = TileActionKind.None, PreferredToolSlot = -1 };
        }

        public static float GetTargetHealth(GameLocation loc, Point tile)
        {
            if (loc == null) return -1f;
            try
            {
                Vector2 tv = new Vector2(tile.X, tile.Y);
                if (loc.terrainFeatures != null && loc.terrainFeatures.TryGetValue(tv, out TerrainFeature tf))
                {
                    if (tf is Tree tree)
                        return tree.falling.Value ? -1f : tree.health.Value;
                    if (tf is FruitTree ft)
                        return ft.health.Value;
                }
                if (loc.resourceClumps != null)
                {
                    for (int i = 0; i < loc.resourceClumps.Count; i++)
                    {
                        ResourceClump rc = loc.resourceClumps[i];
                        if (rc != null && rc.occupiesTile(tile.X, tile.Y))
                            return rc.health.Value;
                    }
                }
                if (loc.objects != null && loc.objects.TryGetValue(tv, out SObject obj) && obj != null)
                {
                    if (obj.IsBreakableStone() || obj.Name == "Stone" || obj.QualifiedItemId == "(O)25")
                        return obj.MinutesUntilReady > 0 ? (float)obj.MinutesUntilReady : -1f;
                }
            }
            catch { }
            return -1f;
        }

        private static bool IsDeliberateCombatUtilityHeld(Farmer who)
        {
            if (who == null) return false;
            try
            {
                // Slingshot & Return Scepter / Wand: player explicitly chose ranged attack or escape
                if (who.CurrentTool is Slingshot || who.CurrentTool is Wand)
                    return true;
                SObject obj = who.ActiveObject;
                if (obj == null)
                    return false;
                // Healing food / elixirs
                if (obj.Edibility > 0)
                    return true;
                string qid = obj.QualifiedItemId ?? string.Empty;
                // Cherry Bomb, Bomb, Mega Bomb, Staircase, Warp Totems
                if (qid == "(O)286" || qid == "(O)287" || qid == "(O)288" || qid == "(BC)71" ||
                    qid == "(O)688" || qid == "(O)689" || qid == "(O)690" || qid == "(O)261" || qid == "(O)886")
                    return true;
                if (obj.HasContextTag("bomb_item") || obj.HasContextTag("totem_item"))
                    return true;
                string nm = obj.Name ?? string.Empty;
                if (nm.IndexOf("Bomb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nm.IndexOf("Warp Totem", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nm.Equals("Staircase", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            return false;
        }

        public static bool TryAutoAttack(GameLocation loc, Farmer who, bool playerActivelyMovingAway, ref int cooldownFrames)
        {
            if (cooldownFrames > 0)
            {
                cooldownFrames--;
                return false;
            }

            // Bug #42: Never interrupt eating or yank away Food/Bombs/Staircases/Warp Totems/Slingshot!
            if (loc == null || who == null || who.UsingTool || who.isEating || who.isRidingHorse() || who.swimming.Value || who.health <= 0)
                return false;
            if (Game1.eventUp && (Game1.CurrentEvent == null || !Game1.CurrentEvent.canPlayerUseTool()))
                return false;
            if (IsDeliberateCombatUtilityHeld(who))
                return false;

            Vector2 playerCenter = who.GetBoundingBox().Center.ToVector2();
            Monster target = FindMonsterNear(loc, playerCenter, playerActivelyMovingAway ? 92f : 122f);
            if (target == null)
                return false;

            // Bug #42: If the player is already holding a valid non-scythe MeleeWeapon (e.g. Crusader sword, Bug Killer, Galaxy Hammer),
            // KEEP their chosen weapon instead of forcefully swapping to highest raw-damage slot!
            int weaponSlot;
            if (who.CurrentTool is MeleeWeapon heldMw && !heldMw.isScythe())
            {
                weaponSlot = who.CurrentToolIndex;
            }
            else
            {
                weaponSlot = FindBestWeaponSlot(who);
                if (weaponSlot < 0)
                    return false;
                if (who.CurrentToolIndex != weaponSlot)
                    who.CurrentToolIndex = weaponSlot;
            }

            Vector2 mCenter = target.GetBoundingBox().Center.ToVector2();
            who.faceGeneralDirection(mCenter);
            cooldownFrames = 13;
            return true;
        }

        public static Monster FindMonsterNear(GameLocation loc, Vector2 worldPoint, float maxDist)
        {
            if (loc?.characters == null)
                return null;

            Monster best = null;
            float bestDistSq = maxDist * maxDist;

            foreach (NPC c in loc.characters)
            {
                if (c is not Monster m)
                    continue;
                if (m.Health <= 0 || m.IsInvisible || m.isInvincible())
                    continue;

                Vector2 mc = m.GetBoundingBox().Center.ToVector2();
                float dSq = Vector2.DistanceSquared(mc, worldPoint);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = m;
                }
            }

            return best;
        }

        public static int FindToolSlot<T>(Farmer who) where T : Tool
        {
            if (who?.Items == null) return -1;
            int total = Math.Min(Math.Max(12, who.MaxItems), who.Items.Count);
            int row1 = Math.Min(12, total);
            // Prefer hotbar row 1 (slots 0..11) first, then scan rows 2-3 (12..35) for 36-slot Vertical Toolbar / deep backpack!
            for (int i = 0; i < row1; i++)
            {
                if (who.Items[i] is T)
                    return i;
            }
            for (int i = row1; i < total; i++)
            {
                if (who.Items[i] is T)
                    return i;
            }
            return -1;
        }

        public static int FindScytheOrWeaponSlot(Farmer who)
        {
            if (who?.Items == null) return -1;
            int total = Math.Min(Math.Max(12, who.MaxItems), who.Items.Count);
            int fallbackWeapon = -1;
            for (int i = 0; i < total; i++)
            {
                if (who.Items[i] is MeleeWeapon mw)
                {
                    if (mw.isScythe())
                        return i;
                    if (fallbackWeapon < 0)
                        fallbackWeapon = i;
                }
            }
            return fallbackWeapon;
        }

        public static int FindBestWeaponSlot(Farmer who)
        {
            if (who?.Items == null) return -1;
            int total = Math.Min(Math.Max(12, who.MaxItems), who.Items.Count);
            int bestSlot = -1;
            int bestScore = -1;
            for (int i = 0; i < total; i++)
            {
                if (who.Items[i] is MeleeWeapon mw && !mw.isScythe())
                {
                    int score = mw.minDamage.Value + mw.maxDamage.Value;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestSlot = i;
                    }
                }
            }
            return bestSlot;
        }
    }
}
