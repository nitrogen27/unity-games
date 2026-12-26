using System;
using System.Collections.Generic;
using UnityEngine;

namespace WolfMini.Level
{
    /// <summary>
    /// Grid-free, world-space level model for the Full3D pipeline. Geometry is
    /// described by sectors (floor/ceiling areas), merged wall segments and
    /// doorways, all in meters, so levels are no longer authored or stored as a
    /// Wolf3D cell grid. Storeys stack by giving sectors different floor
    /// heights; stairwell specs cut openings into a floor plane and run
    /// straight stairs down to the storey below.
    /// </summary>
    [CreateAssetMenu(fileName = "WolfSectorLevelDefinition", menuName = "WolfMini/Wolf Sector Level Definition")]
    public sealed class WolfSectorLevelDefinition : ScriptableObject
    {
        public string levelName = "Wolf Sector Level";
        public List<SectorSpec> sectors = new List<SectorSpec>();
        public List<WallSegmentSpec> walls = new List<WallSegmentSpec>();
        public List<DoorwaySpec> doorways = new List<DoorwaySpec>();
        public List<StairwellSpec> stairwells = new List<StairwellSpec>();
        public List<ClassicUStairCoreSpec> classicStairCores = new List<ClassicUStairCoreSpec>();
        public List<FloorOpeningSpec> floorOpenings = new List<FloorOpeningSpec>();
        public List<LevelPropSpec> props = new List<LevelPropSpec>();
        public List<LevelEnemySpec> enemies = new List<LevelEnemySpec>();
        public Vector3 playerSpawnPosition;
        public float playerSpawnYaw;

        public bool TryValidate(out List<string> errors)
        {
            errors = new List<string>();

            if (sectors == null || sectors.Count == 0)
            {
                errors.Add("Level has no sectors.");
            }
            else
            {
                for (int i = 0; i < sectors.Count; i++)
                {
                    SectorSpec sector = sectors[i];
                    if (sector == null)
                    {
                        errors.Add($"Sector at index {i} is missing.");
                        continue;
                    }

                    if (sector.ceilingHeight <= 0f)
                    {
                        errors.Add($"Sector '{sector.id}' ceiling height must be positive.");
                    }

                    if (sector.floorAreas == null || sector.floorAreas.Count == 0)
                    {
                        errors.Add($"Sector '{sector.id}' has no floor areas.");
                        continue;
                    }

                    foreach (Rect area in sector.floorAreas)
                    {
                        if (area.width <= 0f || area.height <= 0f)
                        {
                            errors.Add($"Sector '{sector.id}' has a degenerate floor area {area}.");
                            break;
                        }
                    }
                }
            }

            if (walls != null)
            {
                for (int i = 0; i < walls.Count; i++)
                {
                    WallSegmentSpec wall = walls[i];
                    if (wall == null)
                    {
                        continue;
                    }

                    if ((wall.end - wall.start).sqrMagnitude < 0.0001f)
                    {
                        errors.Add($"Wall segment at index {i} is degenerate.");
                    }

                    if (wall.height <= 0f)
                    {
                        errors.Add($"Wall segment at index {i} must have positive height.");
                    }
                }
            }

            if (doorways != null)
            {
                for (int i = 0; i < doorways.Count; i++)
                {
                    DoorwaySpec doorway = doorways[i];
                    if (doorway != null && (doorway.width <= 0f || doorway.height <= 0f))
                    {
                        errors.Add($"Doorway at index {i} must have positive size.");
                    }
                }
            }

            if (stairwells != null)
            {
                for (int i = 0; i < stairwells.Count; i++)
                {
                    StairwellSpec stairwell = stairwells[i];
                    if (stairwell == null)
                    {
                        continue;
                    }

                    if (stairwell.opening.width <= 0f || stairwell.opening.height <= 0f)
                    {
                        errors.Add($"Stairwell at index {i} has a degenerate opening {stairwell.opening}.");
                    }

                    if (stairwell.bottomY >= stairwell.topY)
                    {
                        errors.Add($"Stairwell at index {i} must descend: bottomY must lie below topY.");
                    }

                    if (stairwell.stepCount < 2)
                    {
                        errors.Add($"Stairwell at index {i} needs at least two steps.");
                    }
                }
            }

            if (floorOpenings != null)
            {
                for (int i = 0; i < floorOpenings.Count; i++)
                {
                    FloorOpeningSpec opening = floorOpenings[i];
                    if (opening == null)
                    {
                        continue;
                    }

                    if (opening.opening.width <= 0f || opening.opening.height <= 0f)
                    {
                        errors.Add($"Floor opening at index {i} has a degenerate opening {opening.opening}.");
                    }

                    if (opening.bottomY >= opening.topY)
                    {
                        errors.Add($"Floor opening at index {i} must span upward: bottomY must lie below topY.");
                    }
                }
            }

            if (classicStairCores != null)
            {
                for (int i = 0; i < classicStairCores.Count; i++)
                {
                    ClassicUStairCoreSpec core = classicStairCores[i];
                    if (core == null)
                    {
                        continue;
                    }

                    if (core.bottomY >= core.lowerLandingY ||
                        core.lowerLandingY >= core.middleY ||
                        core.middleY >= core.upperLandingY ||
                        core.upperLandingY >= core.topY)
                    {
                        errors.Add($"Classic stair core at index {i} needs bottom < lower landing < middle < upper landing < top.");
                    }

                    if (core.flightWidth <= 0f || core.flightRun <= 0f || core.landingDepth <= 0f ||
                        core.dividerThickness <= 0f || core.wallThickness <= 0f || core.landingSlabThickness <= 0f)
                    {
                        errors.Add($"Classic stair core at index {i} must have positive flight, landing, divider, wall and slab dimensions.");
                    }

                    if (core.stepCount < 2 || core.portalHeight <= 0f || core.enclosureTopY <= core.topY)
                    {
                        errors.Add($"Classic stair core at index {i} has invalid steps, portal height or enclosure top.");
                    }

                    if (core.roomArea.width <= 0f || core.roomArea.height <= 0f ||
                        !core.roomArea.Overlaps(core.ShaftOpening))
                    {
                        errors.Add($"Classic stair core at index {i} must overlap a positive room area.");
                    }

                    const float stairRoomEpsilon = 0.001f;
                    Rect shaft = core.ShaftOpening;
                    if (shaft.xMin < core.roomArea.xMin - stairRoomEpsilon ||
                        shaft.xMax > core.roomArea.xMax + stairRoomEpsilon ||
                        shaft.yMin < core.roomArea.yMin - stairRoomEpsilon ||
                        shaft.yMax > core.roomArea.yMax + stairRoomEpsilon)
                    {
                        errors.Add($"Classic stair core at index {i} must fit completely inside its room area.");
                    }
                }
            }

            if (sectors != null && sectors.Count > 0 && !ContainsPointOnFloor(playerSpawnPosition))
            {
                errors.Add($"Player spawn {playerSpawnPosition} is not inside any sector floor area.");
            }

            return errors.Count == 0;
        }

        /// <summary>True when the XZ position lies inside a sector floor area or a doorway threshold.</summary>
        public bool ContainsPointOnFloor(Vector3 position)
        {
            var point = new Vector2(position.x, position.z);

            if (sectors != null)
            {
                foreach (SectorSpec sector in sectors)
                {
                    if (sector?.floorAreas == null)
                    {
                        continue;
                    }

                    foreach (Rect area in sector.floorAreas)
                    {
                        if (area.Contains(point))
                        {
                            return true;
                        }
                    }
                }
            }

            if (doorways != null)
            {
                foreach (DoorwaySpec doorway in doorways)
                {
                    if (doorway == null)
                    {
                        continue;
                    }

                    float half = doorway.width * 0.5f;
                    if (Mathf.Abs(point.x - doorway.center.x) <= half && Mathf.Abs(point.y - doorway.center.y) <= half)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>A room or corridor: floor/ceiling coverage as world-space XZ rectangles.</summary>
    [Serializable]
    public sealed class SectorSpec
    {
        public string id = "S1";
        public float floorY;
        public float ceilingHeight = 2f;

        /// <summary>World-space XZ rectangles (Rect.y is the Z coordinate).</summary>
        public List<Rect> floorAreas = new List<Rect>();

        public Color floorColor = new Color32(112, 112, 112, 255);
        public Color ceilingColor = new Color32(56, 56, 56, 255);
    }

    /// <summary>
    /// One straight wall run. The visible face points toward
    /// Vector3.Cross(Vector3.up, end - start), i.e. the walkable side lies on
    /// that side of the segment.
    /// </summary>
    [Serializable]
    public sealed class WallSegmentSpec
    {
        public Vector2 start;
        public Vector2 end;
        public float baseY;
        public float height = 2f;

        /// <summary>Material style; keeps the legacy wall value so the material library lookup applies.</summary>
        public int style = 1;
    }

    [Serializable]
    public sealed class DoorwaySpec
    {
        /// <summary>World XZ center of the doorway threshold.</summary>
        public Vector2 center;
        public float baseY;

        /// <summary>Ceiling height above the threshold, for the lintel band over the door.</summary>
        public float ceilingHeight = 2f;

        /// <summary>True when the door slab runs along the Z axis.</summary>
        public bool alongZ;
        public float width = 2f;
        public float height = 2f;
        public string type = "normal";

        /// <summary>
        /// Wall style of the doorway jambs; matches the flanking walls so the
        /// opening reads as cut into the same wall.
        /// </summary>
        public int headerStyle = 1;

        /// <summary>
        /// Direction (+1/-1 along the slab axis) the single slab retracts into;
        /// the converter picks a side with enough solid wall to hide the slab.
        /// </summary>
        public int slideSign = 1;
    }

    /// <summary>
    /// Rectangular opening cut into a floor plane with a straight staircase
    /// descending to the storey below. The shaft's side walls carry a wall
    /// style so the opening reads as cut into the same walls; treads and
    /// risers use the floor material with scaled-down tiles.
    /// </summary>
    [Serializable]
    public sealed class StairwellSpec
    {
        /// <summary>World-space XZ rectangle cut out of the floor at <see cref="topY"/> (Rect.y is the Z coordinate).</summary>
        public Rect opening;

        /// <summary>Floor plane the opening is cut into.</summary>
        public float topY;

        /// <summary>Floor the stairs land on.</summary>
        public float bottomY = -2f;

        /// <summary>True when the stairs run along the Z axis.</summary>
        public bool alongZ = true;

        /// <summary>+1 descends toward the positive run axis, -1 toward the negative one.</summary>
        public int descendSign = 1;

        public int stepCount = 16;

        /// <summary>Wall style of the shaft side walls; matches the surrounding room walls.</summary>
        public int wallStyle = 1;

        /// <summary>
        /// Guard the pit edges on the top floor with railings even when the
        /// stairwell does not border an atrium void: stair-room pits are
        /// surrounded by walkable floor, so their long sides and the drop
        /// over the mouth need rails. The head end always stays open as the
        /// stair entry.
        /// </summary>
        public bool guardPitSides;

        /// <summary>Thickness of the shaft walls (one brick), so their tops and ends read as solid masonry.</summary>
        public float wallThickness = 0.45f;

        /// <summary>How many times smaller the floor tiles on the steps are than on the room floor.</summary>
        public float treadUvScale = 4f;
    }

    /// <summary>
    /// A self-contained enclosed U-shaped stair core. All dimensions share one
    /// local frame, so flights, landing, shaft cut, masonry enclosure and the
    /// three storey portals meet on exact common boundaries instead of being
    /// assembled from overlapping generic openings.
    /// </summary>
    [Serializable]
    public sealed class ClassicUStairCoreSpec
    {
        public string id = "Classic U Stair";

        /// <summary>The original room footprint; the front masonry facade spans its full lateral width.</summary>
        public Rect roomArea;

        /// <summary>Upper-flight center at its top edge, just inside the front facade.</summary>
        public Vector2 origin;

        public bool alongZ;
        public int runSign = 1;

        /// <summary>Side of the upper lane occupied by the lower lane in local lateral coordinates.</summary>
        public int lowerLaneSign = -1;

        public float bottomY = -4.65f;
        public float lowerLandingY = -2.325f;
        public float middleY;
        public float upperLandingY = 2.325f;
        public float topY = 4.65f;
        public float enclosureTopY = 8.85f;

        public float flightWidth = 3.6f;
        public float dividerThickness = 0.36f;
        public float flightRun = 7.2f;
        public float landingDepth = 3.6f;
        public float wallThickness = 0.36f;
        public float landingSlabThickness = 0.30f;
        public float portalHeight = 3.6f;
        public int stepCount = 8;
        public int wallStyle = 1;
        public float treadUvScale = 4f;

        public Vector2 RunAxis => alongZ
            ? new Vector2(0f, runSign >= 0 ? 1f : -1f)
            : new Vector2(runSign >= 0 ? 1f : -1f, 0f);

        public Vector2 LateralAxis => alongZ ? Vector2.right : Vector2.up;

        public float LowerLaneOffset => (lowerLaneSign >= 0 ? 1f : -1f) * (flightWidth + dividerThickness);

        public float LateralMin => Mathf.Min(-flightWidth * 0.5f, LowerLaneOffset - flightWidth * 0.5f);
        public float LateralMax => Mathf.Max(flightWidth * 0.5f, LowerLaneOffset + flightWidth * 0.5f);

        public Vector2 LocalToWorld(float run, float lateral)
        {
            return origin + RunAxis * run + LateralAxis * lateral;
        }

        public Rect UpperFlight => LocalRect(0f, flightRun, -flightWidth * 0.5f, flightWidth * 0.5f);
        public Rect LowerFlight => LocalRect(0f, flightRun, LowerLaneOffset - flightWidth * 0.5f, LowerLaneOffset + flightWidth * 0.5f);
        public Rect LandingArea => LocalRect(flightRun, flightRun + landingDepth, LateralMin, LateralMax);
        public Rect ShaftOpening => LocalRect(0f, flightRun + landingDepth, LateralMin, LateralMax);

        public Rect LocalRect(float runMin, float runMax, float lateralMin, float lateralMax)
        {
            Vector2 a = LocalToWorld(runMin, lateralMin);
            Vector2 b = LocalToWorld(runMin, lateralMax);
            Vector2 c = LocalToWorld(runMax, lateralMin);
            Vector2 d = LocalToWorld(runMax, lateralMax);
            return Rect.MinMaxRect(
                Mathf.Min(a.x, b.x, c.x, d.x),
                Mathf.Min(a.y, b.y, c.y, d.y),
                Mathf.Max(a.x, b.x, c.x, d.x),
                Mathf.Max(a.y, b.y, c.y, d.y));
        }
    }

    /// <summary>A closed rectangular wall prism following a world-space XZ segment.</summary>
    [Serializable]
    public sealed class WallBoxSpec
    {
        public Vector2 start;
        public Vector2 end;
        public float baseY;
        public float height = 2f;
        public float thickness = 0.28f;
        public int style = 1;
    }

    /// <summary>
    /// Rectangular vertical void that cuts floor/ceiling planes between storeys
    /// without adding stairs. Used for simple atrium openings and gallery edges.
    /// </summary>
    [Serializable]
    public sealed class FloorOpeningSpec
    {
        /// <summary>World-space XZ rectangle to cut out (Rect.y is the Z coordinate).</summary>
        public Rect opening;

        /// <summary>Highest floor plane that is cut by this opening.</summary>
        public float topY;

        /// <summary>Lower floor plane under the opening; this floor is left intact.</summary>
        public float bottomY = -2f;

        /// <summary>Wall style used on the exposed slab edge around the opening.</summary>
        public int wallStyle = 1;
    }

    [Serializable]
    public sealed class LevelPropSpec
    {
        /// <summary>World position at floor level.</summary>
        public Vector3 position;
        public int typeIndex;
        public string typeName = "";
    }

    [Serializable]
    public sealed class LevelEnemySpec
    {
        /// <summary>World position at floor level.</summary>
        public Vector3 position;
        public string type = "guard";
        public float yaw;
        public bool patrol;
        public int difficulty;
    }
}
