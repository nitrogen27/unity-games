using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WolfMini.Core;
using WolfMini.EditorTools;
using WolfMini.Level;
using WolfMini.Rendering;

namespace HelloWorldRoom.Editor.Tests
{
    public sealed class WolfSectorLevelTests
    {
        private const string Level0Path = "Assets/Data/WolfRepo/level0.json";

        private WolfLevelDefinition grid;
        private WolfSectorLevelDefinition sector;

        [SetUp]
        public void Convert()
        {
            grid = ScriptableObject.CreateInstance<WolfLevelDefinition>();
            sector = ScriptableObject.CreateInstance<WolfSectorLevelDefinition>();
            WolfFull3DImporter.PopulateFromRepoJson(grid, File.ReadAllText(Level0Path));
            WolfSectorLevelConverter.PopulateFromGrid(sector, grid);
        }

        [TearDown]
        public void Destroy()
        {
            Object.DestroyImmediate(grid);
            Object.DestroyImmediate(sector);
        }

        [Test]
        public void ConversionPreservesContentAndValidates()
        {
            GridFloorSpec floor = grid.floors[0];
            Assert.That(sector.doorways, Has.Count.EqualTo(floor.doors.Count));
            Assert.That(sector.props, Has.Count.EqualTo(floor.statics.Count));
            Assert.That(sector.enemies, Has.Count.EqualTo(floor.enemies.Count));
            Assert.That(sector.TryValidate(out List<string> errors), Is.True, string.Join("\n", errors));

            foreach (DoorwaySpec doorway in sector.doorways)
            {
                // Square floor-to-ceiling opening: nothing to patch above the door.
                Assert.That(doorway.height, Is.EqualTo(WolfMiniConstants.WallHeight).Within(0.001f));
                Assert.That(doorway.width, Is.EqualTo(doorway.height).Within(0.001f));
                Assert.That(doorway.ceilingHeight, Is.EqualTo(WolfMiniConstants.WallHeight).Within(0.001f));
            }
        }

        [Test]
        public void SectorAreasCoverExactlyTheWalkableCells()
        {
            GridFloorSpec floor = grid.floors[0];
            int emptyCells = 0;
            for (int z = 0; z < floor.height; z++)
            {
                for (int x = 0; x < floor.width; x++)
                {
                    if (floor.WallAt(x, z) == 0)
                    {
                        emptyCells++;
                    }
                }
            }

            float cellArea = WolfMiniConstants.CellSize * WolfMiniConstants.CellSize;
            float coveredArea = 0f;
            foreach (SectorSpec spec in sector.sectors)
            {
                foreach (Rect area in spec.floorAreas)
                {
                    coveredArea += area.width * area.height;
                }
            }

            Assert.That(coveredArea, Is.EqualTo(emptyCells * cellArea).Within(0.01f));
        }

        [Test]
        public void WallSegmentsAreMergedRuns()
        {
            GridFloorSpec floor = grid.floors[0];
            int rawFaces = 0;
            for (int z = 0; z < floor.height; z++)
            {
                for (int x = 0; x < floor.width; x++)
                {
                    if (floor.WallAt(x, z) <= 0)
                    {
                        continue;
                    }

                    // Faces toward door cells are not emitted: the widened
                    // doorway provides its own jambs.
                    if (floor.WallAt(x + 1, z) == 0) rawFaces++;
                    if (floor.WallAt(x - 1, z) == 0) rawFaces++;
                    if (floor.WallAt(x, z + 1) == 0) rawFaces++;
                    if (floor.WallAt(x, z - 1) == 0) rawFaces++;
                }
            }

            Assert.That(sector.walls, Is.Not.Empty);
            Assert.That(sector.walls.Count, Is.LessThan(rawFaces), "Collinear faces must merge into segments.");

            bool anyMerged = false;
            float totalLength = 0f;
            foreach (WallSegmentSpec wall in sector.walls)
            {
                float length = (wall.end - wall.start).magnitude;
                totalLength += length;
                Assert.That(length, Is.GreaterThanOrEqualTo(WolfMiniConstants.CellSize - 0.001f));
                if (length > WolfMiniConstants.CellSize + 0.001f)
                {
                    anyMerged = true;
                }
            }

            Assert.That(anyMerged, Is.True, "At least one wall run should span multiple cells.");
            Assert.That(totalLength, Is.EqualTo(rawFaces * WolfMiniConstants.CellSize).Within(0.01f),
                "Merging must preserve total wall length.");
        }

        [Test]
        public void SpawnLandsInsideASector()
        {
            Assert.That(sector.ContainsPointOnFloor(sector.playerSpawnPosition), Is.True);
        }

        [Test]
        public void StackedStoreysExactlyMirrorTheMiddleFloor()
        {
            int sectors = sector.sectors.Count;
            int walls = sector.walls.Count;
            int doorways = sector.doorways.Count;
            int props = sector.props.Count;
            int enemies = sector.enemies.Count;
            float middleWallHeight = sector.walls[0].height;

            WolfSectorLevelConverter.AddStackedStoreysWithStairwells(sector);

            Assert.That(sector.TryValidate(out List<string> errors), Is.True, string.Join("\n", errors));

            // Five legacy straight flights remain. The two compact U-stairs
            // are now independent unified cores, not four generic stairwells.
            Assert.That(sector.stairwells, Has.Count.EqualTo(5));

            // The whole floor is duplicated twice: same rooms, walls, doors
            // and content one storey below and one above. The two enclosed
            // stair cores add their own structural geometry and ten lamps,
            // without pretending either intermediate landing is a room sector.
            Assert.That(sector.sectors, Has.Count.EqualTo(sectors * 3));
            Assert.That(sector.walls, Has.Count.EqualTo(walls * 3));
            Assert.That(sector.doorways, Has.Count.EqualTo(doorways * 3));
            Assert.That(sector.props, Has.Count.EqualTo(props * 3 + 10));
            Assert.That(sector.enemies, Has.Count.EqualTo(enemies * 3));
            Assert.That(sector.classicStairCores, Has.Count.EqualTo(2));
            foreach (ClassicUStairCoreSpec core in sector.classicStairCores)
            {
                Assert.That(core.stepCount, Is.EqualTo(8));
                Assert.That(core.flightWidth, Is.EqualTo(WolfMiniConstants.CellSize).Within(0.001f));
                Assert.That(core.wallThickness, Is.EqualTo(0.36f).Within(0.001f));
                Assert.That(core.ShaftOpening.width, Is.GreaterThan(0f));
                Assert.That(core.ShaftOpening.height, Is.GreaterThan(0f));
            }

            // Storeys are separated by a slab so nothing of a storey touches
            // the floor plane of the one above.
            float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;
            for (int i = 0; i < sectors; i++)
            {
                SectorSpec middle = sector.sectors[i];
                SectorSpec lower = sector.sectors[sectors + i];
                SectorSpec upper = sector.sectors[sectors * 2 + i];
                Assert.That(lower.floorY, Is.EqualTo(middle.floorY - storey).Within(0.001f));
                Assert.That(upper.floorY, Is.EqualTo(middle.floorY + storey).Within(0.001f));
                Assert.That(lower.ceilingHeight, Is.EqualTo(middle.ceilingHeight).Within(0.001f));
                Assert.That(upper.ceilingHeight, Is.EqualTo(middle.ceilingHeight).Within(0.001f));
                Assert.That(lower.floorAreas, Is.EqualTo(middle.floorAreas));
                Assert.That(upper.floorAreas, Is.EqualTo(middle.floorAreas));
            }

            for (int i = 0; i < doorways; i++)
            {
                DoorwaySpec middle = sector.doorways[i];
                DoorwaySpec lower = sector.doorways[doorways + i];
                DoorwaySpec upper = sector.doorways[doorways * 2 + i];
                Assert.That(lower.baseY, Is.EqualTo(middle.baseY - storey).Within(0.001f));
                Assert.That(upper.baseY, Is.EqualTo(middle.baseY + storey).Within(0.001f));
                Assert.That(lower.center, Is.EqualTo(middle.center));
                Assert.That(upper.center, Is.EqualTo(middle.center));
                Assert.That(lower.type, Is.EqualTo(middle.type));
                Assert.That(upper.type, Is.EqualTo(middle.type));
            }

            // Storeys under another storey close the slab band: their walls
            // run from their floor up to the floor plane above. The top storey
            // keeps the plain wall height.
            for (int i = 0; i < walls; i++)
            {
                WallSegmentSpec middle = sector.walls[i];
                WallSegmentSpec lower = sector.walls[walls + i];
                WallSegmentSpec upper = sector.walls[walls * 2 + i];
                Assert.That(lower.baseY, Is.EqualTo(middle.baseY - storey).Within(0.001f));
                Assert.That(lower.baseY + lower.height, Is.EqualTo(middle.baseY).Within(0.001f));
                Assert.That(middle.baseY + middle.height, Is.EqualTo(upper.baseY).Within(0.001f));
                Assert.That(upper.height, Is.EqualTo(middleWallHeight).Within(0.001f));
            }

            foreach (StairwellSpec stairwell in sector.stairwells)
            {
                // The remaining generic flights each span one complete storey.
                float span = stairwell.topY - stairwell.bottomY;
                Assert.That(span, Is.EqualTo(storey).Within(0.001f));

                // Steps stay climbable for the character controller, both ways.
                float riser = span / stairwell.stepCount;
                Assert.That(riser, Is.LessThanOrEqualTo(WolfMiniConstants.PlayerStepOffset));
            }

            float cell = WolfMiniConstants.CellSize;

            // West arm of the T-bar (cells x 28..40, z 1..3): stairs down from
            // the middle floor, on the middle cell row so one-cell walk-around
            // strips remain at z 1 and z 3.
            StairwellSpec westStair = sector.stairwells[0];
            Assert.That(westStair.topY, Is.EqualTo(0f).Within(0.001f));
            Assert.That(westStair.bottomY, Is.EqualTo(-storey).Within(0.001f));
            Assert.That(westStair.opening.xMin, Is.EqualTo(30 * cell).Within(0.001f));
            Assert.That(westStair.opening.xMax, Is.EqualTo(33 * cell).Within(0.001f));
            Assert.That(westStair.opening.yMin, Is.EqualTo(2 * cell).Within(0.001f));
            Assert.That(westStair.opening.yMax, Is.EqualTo(3 * cell).Within(0.001f));

            // East arm: stairs up to the top storey, mirroring the west arm
            // around the T junction (cells x 33..35).
            StairwellSpec eastStair = sector.stairwells[1];
            Assert.That(eastStair.topY, Is.EqualTo(storey).Within(0.001f));
            Assert.That(eastStair.bottomY, Is.EqualTo(0f).Within(0.001f));
            Assert.That(eastStair.opening.xMin, Is.EqualTo(36 * cell).Within(0.001f));
            Assert.That(eastStair.opening.xMax, Is.EqualTo(39 * cell).Within(0.001f));
            Assert.That(eastStair.opening.yMin, Is.EqualTo(2 * cell).Within(0.001f));
            Assert.That(eastStair.opening.yMax, Is.EqualTo(3 * cell).Within(0.001f));

            // The hall staircase stays inside the big south hall (cells
            // x 27..41, z 27..33), clear of the chandelier row at z 30.
            Rect hallOpening = sector.stairwells[2].opening;
            Assert.That(hallOpening.xMin, Is.GreaterThanOrEqualTo(28 * cell - 0.001f));
            Assert.That(hallOpening.xMax, Is.LessThanOrEqualTo(41 * cell + 0.001f));
            Assert.That(hallOpening.yMin, Is.GreaterThanOrEqualTo(28 * cell - 0.001f));
            Assert.That(hallOpening.yMax, Is.LessThanOrEqualTo(30 * cell + 0.001f));

            // The scissor pair shares the stair room (cells x 37..42, z 5..8):
            // full-storey flights in the outer one-cell lanes with the middle
            // lane left as the landing. The lower flight's head and the upper
            // flight's mouth meet at the west end on the middle floor, and
            // both pits ask for guard railings.
            StairwellSpec lowerFlight = sector.stairwells[3];
            Assert.That(lowerFlight.topY, Is.EqualTo(0f).Within(0.001f));
            Assert.That(lowerFlight.bottomY, Is.EqualTo(-storey).Within(0.001f));
            Assert.That(lowerFlight.opening.xMin, Is.EqualTo(38 * cell).Within(0.001f));
            Assert.That(lowerFlight.opening.xMax, Is.EqualTo(41 * cell).Within(0.001f));
            Assert.That(lowerFlight.opening.yMin, Is.EqualTo(5 * cell).Within(0.001f));
            Assert.That(lowerFlight.opening.yMax, Is.EqualTo(6 * cell).Within(0.001f));
            Assert.That(lowerFlight.descendSign, Is.EqualTo(1));
            Assert.That(lowerFlight.guardPitSides, Is.True);

            StairwellSpec upperFlight = sector.stairwells[4];
            Assert.That(upperFlight.topY, Is.EqualTo(storey).Within(0.001f));
            Assert.That(upperFlight.bottomY, Is.EqualTo(0f).Within(0.001f));
            Assert.That(upperFlight.opening.xMin, Is.EqualTo(38 * cell).Within(0.001f));
            Assert.That(upperFlight.opening.xMax, Is.EqualTo(41 * cell).Within(0.001f));
            Assert.That(upperFlight.opening.yMin, Is.EqualTo(7 * cell).Within(0.001f));
            Assert.That(upperFlight.opening.yMax, Is.EqualTo(8 * cell).Within(0.001f));
            Assert.That(upperFlight.descendSign, Is.EqualTo(-1));
            Assert.That(upperFlight.guardPitSides, Is.True);

            // The hall atrium spans all three storeys: one void from the top
            // hall floor down, with only the lower hall floor intact under it.
            // U-stair shafts are owned by their cores, so the only generic
            // floor opening is still the big south-hall atrium.
            Assert.That(sector.floorOpenings, Has.Count.EqualTo(1));
            Assert.That(sector.floorOpenings[0].topY, Is.EqualTo(storey).Within(0.001f));
            Assert.That(sector.floorOpenings[0].bottomY, Is.EqualTo(-storey).Within(0.001f));
        }

        [Test]
        public void ScissorStairRoomGrowsOneCellEastWithLamps()
        {
            float cell = WolfMiniConstants.CellSize;
            int props = sector.props.Count;

            WolfSectorLevelConverter.PrepareScissorStairRoom(sector);

            // The stair room's floor area now spans cells x 37..42.
            bool found = false;
            Rect area = default;
            foreach (SectorSpec spec in sector.sectors)
            {
                foreach (Rect floorArea in spec.floorAreas)
                {
                    if (Mathf.Abs(floorArea.xMin - 37 * cell) < 0.01f &&
                        Mathf.Abs(floorArea.yMin - 5 * cell) < 0.01f)
                    {
                        area = floorArea;
                        found = true;
                    }
                }
            }

            Assert.That(found, Is.True, "Stair room floor area is missing.");
            Assert.That(area.width, Is.EqualTo(5 * cell).Within(0.001f));
            Assert.That(area.height, Is.EqualTo(3 * cell).Within(0.001f));

            // No wall face remains on the old east line inside the room; the
            // moved east wall closes the new line over the full room depth.
            float movedLength = 0f;
            foreach (WallSegmentSpec wall in sector.walls)
            {
                bool vertical = Mathf.Abs(wall.start.x - wall.end.x) < 0.01f;
                if (!vertical ||
                    wall.start.y < 5 * cell - 0.01f || wall.start.y > 8 * cell + 0.01f ||
                    wall.end.y < 5 * cell - 0.01f || wall.end.y > 8 * cell + 0.01f)
                {
                    continue;
                }

                Assert.That(Mathf.Abs(wall.start.x - 41 * cell), Is.GreaterThan(0.01f),
                    "A wall face survived on the old east line.");
                if (Mathf.Abs(wall.start.x - 42 * cell) < 0.01f)
                {
                    movedLength += Mathf.Abs(wall.end.y - wall.start.y);
                }
            }

            Assert.That(movedLength, Is.EqualTo(3 * cell).Within(0.01f));

            // Two ceiling lamps light the landing lane, and the level still
            // validates with the widened room.
            Assert.That(sector.props, Has.Count.EqualTo(props + 2));
            Assert.That(sector.props[props].typeIndex, Is.EqualTo(WolfLevelContent.CeilLightTypeIndex));
            Assert.That(sector.props[props + 1].typeIndex, Is.EqualTo(WolfLevelContent.CeilLightTypeIndex));
            Assert.That(sector.TryValidate(out List<string> errors), Is.True, string.Join("\n", errors));
        }

        [Test]
        public void GuardedUpperFlightOmitsWallOppositeEntranceDoor()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                MeshFilter geometry = FindDescendant(root.transform, "Level Geometry")?.GetComponent<MeshFilter>();
                Assert.That(geometry, Is.Not.Null);

                float cell = WolfMiniConstants.CellSize;
                float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;
                StairwellSpec lowerFlight = sector.stairwells[3];
                StairwellSpec upperFlight = sector.stairwells[4];

                // The lower flight keeps its west head enclosure below the
                // middle floor. Only the upper flight's east head wall — the
                // partition visible directly opposite the door — is omitted.
                Assert.That(
                    HasVerticalQuad(
                        geometry.sharedMesh,
                        lowerFlight.opening.xMin - lowerFlight.wallThickness,
                        lowerFlight.opening.yMin - lowerFlight.wallThickness,
                        lowerFlight.opening.yMax + lowerFlight.wallThickness,
                        -storey,
                        0f),
                    Is.True);
                Assert.That(
                    HasVerticalQuad(
                        geometry.sharedMesh,
                        upperFlight.opening.xMax + upperFlight.wallThickness,
                        upperFlight.opening.yMin - upperFlight.wallThickness,
                        upperFlight.opening.yMax + upperFlight.wallThickness,
                        0f,
                        storey),
                    Is.False);
                Assert.That(
                    HasVerticalZQuad(
                        geometry.sharedMesh,
                        upperFlight.opening.yMin,
                        upperFlight.opening.xMin,
                        upperFlight.opening.xMax,
                        0f,
                        storey),
                    Is.False);
                Assert.That(
                    HasVerticalZQuad(
                        geometry.sharedMesh,
                        upperFlight.opening.yMin - upperFlight.wallThickness,
                        upperFlight.opening.xMin,
                        upperFlight.opening.xMax,
                        0f,
                        storey),
                    Is.False);

                Assert.That(upperFlight.opening.xMax, Is.EqualTo(41 * cell).Within(0.001f));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void EastClassicCoreUsesCompactComfortableUnifiedGeometry()
        {
            float cell = WolfMiniConstants.CellSize;
            float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;
            float lowerLandingY = -storey * 0.5f;
            float upperLandingY = storey * 0.5f;

            WolfSectorLevelConverter.AddStackedStoreysWithStairwells(sector);

            Assert.That(sector.TryValidate(out List<string> errors), Is.True, string.Join("\n", errors));

            ClassicUStairCoreSpec core = sector.classicStairCores[0];
            Assert.That(core.id, Is.EqualTo("S6_ClassicCore"));
            Assert.That(core.roomArea, Is.EqualTo(new Rect(37f * cell, 9f * cell, 4f * cell, 4f * cell)));
            Assert.That(core.origin, Is.EqualTo(new Vector2(37f * cell + 2f, 11.5f * cell)));
            Assert.That(core.runSign, Is.EqualTo(1));
            Assert.That(core.bottomY, Is.EqualTo(-storey).Within(0.001f));
            Assert.That(core.lowerLandingY, Is.EqualTo(lowerLandingY).Within(0.001f));
            Assert.That(core.middleY, Is.EqualTo(0f).Within(0.001f));
            Assert.That(core.upperLandingY, Is.EqualTo(upperLandingY).Within(0.001f));
            Assert.That(core.topY, Is.EqualTo(storey).Within(0.001f));
            Assert.That(core.flightWidth, Is.EqualTo(cell).Within(0.001f));
            Assert.That(core.flightRun, Is.EqualTo(7.2f).Within(0.001f));
            Assert.That(core.landingDepth, Is.EqualTo(cell).Within(0.001f));
            Assert.That(core.flightRun / core.stepCount, Is.EqualTo(0.9f).Within(0.001f));
            Assert.That(core.stepCount, Is.EqualTo(8));
            foreach (float span in new[]
            {
                core.lowerLandingY - core.bottomY,
                core.middleY - core.lowerLandingY,
                core.upperLandingY - core.middleY,
                core.topY - core.upperLandingY
            })
            {
                Assert.That(span / core.stepCount, Is.EqualTo(0.290625f).Within(0.001f));
            }

            AssertRect(core.UpperFlight, Rect.MinMaxRect(135.2f, 39.6f, 142.4f, 43.2f));
            AssertRect(core.LowerFlight, Rect.MinMaxRect(135.2f, 35.64f, 142.4f, 39.24f));
            AssertRect(core.LandingArea, Rect.MinMaxRect(142.4f, 35.64f, 146.0f, 43.2f));
            AssertRect(core.ShaftOpening, Rect.MinMaxRect(135.2f, 35.64f, 146.0f, 43.2f));

            // The door and upper portal share an axis; the vestibule leaves a
            // short two-metre approach before the first tread.
            Assert.That(core.UpperFlight.center.y, Is.EqualTo(11.5f * cell).Within(0.001f));
            Assert.That(core.origin.x - core.roomArea.xMin, Is.EqualTo(2f).Within(0.001f));
            Assert.That(core.roomArea.xMax - core.ShaftOpening.xMax, Is.GreaterThan(1.5f));
            Assert.That(core.ShaftOpening.yMin - core.roomArea.yMin, Is.GreaterThan(3f));
            Assert.That(core.roomArea.yMax - core.ShaftOpening.yMax, Is.GreaterThan(3f));
            Assert.That(core.enclosureTopY - core.topY,
                Is.GreaterThan(WolfMiniConstants.PlayerHeight + 0.3f));
            Assert.That(sector.floorOpenings, Has.Count.EqualTo(1));
        }

        [Test]
        public void WestClassicCoreIsAnExactMirrorOfTheEastCore()
        {
            float cell = WolfMiniConstants.CellSize;
            float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;

            WolfSectorLevelConverter.AddStackedStoreysWithStairwells(sector);

            Assert.That(sector.TryValidate(out List<string> errors), Is.True, string.Join("\n", errors));

            ClassicUStairCoreSpec east = sector.classicStairCores[0];
            ClassicUStairCoreSpec west = sector.classicStairCores[1];
            Assert.That(west.id, Is.EqualTo("S5_ClassicCore"));
            Assert.That(west.roomArea, Is.EqualTo(new Rect(28f * cell, 9f * cell, 4f * cell, 4f * cell)));
            Assert.That(west.origin, Is.EqualTo(new Vector2(32f * cell - 2f, 11.5f * cell)));
            Assert.That(west.runSign, Is.EqualTo(-1));
            AssertRect(west.UpperFlight, Rect.MinMaxRect(106.0f, 39.6f, 113.2f, 43.2f));
            AssertRect(west.LowerFlight, Rect.MinMaxRect(106.0f, 35.64f, 113.2f, 39.24f));
            AssertRect(west.LandingArea, Rect.MinMaxRect(102.4f, 35.64f, 106.0f, 43.2f));
            AssertRect(west.ShaftOpening, Rect.MinMaxRect(102.4f, 35.64f, 113.2f, 43.2f));
            Assert.That(west.flightWidth, Is.EqualTo(east.flightWidth));
            Assert.That(west.flightRun, Is.EqualTo(east.flightRun));
            Assert.That(west.landingDepth, Is.EqualTo(east.landingDepth));
            Assert.That(west.stepCount, Is.EqualTo(east.stepCount));
            Assert.That(west.origin.x + east.origin.x, Is.EqualTo(69f * cell).Within(0.001f));

            int lightStart = sector.props.Count - 10;
            AssertVector3(sector.props[lightStart].position, new Vector3(144.2f, 0f, 39.42f));
            AssertVector3(sector.props[lightStart + 1].position, new Vector3(134.2f, 0f, 41.4f));
            AssertVector3(sector.props[lightStart + 2].position, new Vector3(134.2f, -storey, 41.4f));
            AssertVector3(sector.props[lightStart + 3].position, new Vector3(144.2f, storey, 39.42f));
            AssertVector3(sector.props[lightStart + 4].position, new Vector3(134.2f, storey, 41.4f));
            AssertVector3(sector.props[lightStart + 5].position, new Vector3(104.2f, 0f, 39.42f));
            AssertVector3(sector.props[lightStart + 6].position, new Vector3(114.2f, 0f, 41.4f));
            AssertVector3(sector.props[lightStart + 7].position, new Vector3(114.2f, -storey, 41.4f));
            AssertVector3(sector.props[lightStart + 8].position, new Vector3(104.2f, storey, 39.42f));
            AssertVector3(sector.props[lightStart + 9].position, new Vector3(114.2f, storey, 41.4f));
        }

        [Test]
        public void ClassicCoreBuildsTwoSlabsClosedWallsAndNoRoomPerimeterRails()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                MeshFilter geometry = FindDescendant(root.transform, "Level Geometry")?.GetComponent<MeshFilter>();
                Assert.That(geometry, Is.Not.Null);

                float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;
                float lowerLandingY = -storey * 0.5f;
                float upperLandingY = storey * 0.5f;

                // Both full-cell 3.6 m turn landings have closed undersides.
                Assert.That(
                    HasHorizontalQuad(geometry.sharedMesh, lowerLandingY, 142.4f, 146.0f, 35.64f, 43.2f),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(geometry.sharedMesh, lowerLandingY - 0.30f, 142.4f, 146.0f, 35.64f, 43.2f),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(geometry.sharedMesh, upperLandingY, 142.4f, 146.0f, 35.64f, 43.2f),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(geometry.sharedMesh, upperLandingY - 0.30f, 142.4f, 146.0f, 35.64f, 43.2f),
                    Is.True);

                // The southern outer wall has a real 36 cm top cap and joins
                // the facade and back wall as one closed masonry core.
                Assert.That(
                    HasHorizontalQuad(
                        geometry.sharedMesh,
                        storey + WolfMiniConstants.WallHeight,
                        135.02f,
                        146.18f,
                        35.28f,
                        35.64f),
                    Is.True);

                // First tread uses a generous 0.90 m going and is flush with
                // the upper floor at the portal.
                Assert.That(
                    HasHorizontalQuad(geometry.sharedMesh, 0f, 135.2f, 136.1f, 39.6f, 43.2f),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(geometry.sharedMesh, storey, 135.2f, 136.1f, 39.6f, 43.2f),
                    Is.True);

                // Landing lamps attach to real stair-core surfaces instead of
                // the removed middle-storey ceiling. The lower lamp hangs
                // under the upper turn slab; the other stays at the top ceiling.
                var landingLampCapYs = new List<float>();
                foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                {
                    if (child.name == "ceilLight cap 144,39")
                    {
                        landingLampCapYs.Add(child.position.y);
                    }
                }

                landingLampCapYs.Sort();
                Assert.That(landingLampCapYs, Has.Count.EqualTo(2));
                Assert.That(
                    landingLampCapYs[0],
                    Is.EqualTo(upperLandingY - 0.30f - 0.05f * WolfMiniConstants.WorldScale).Within(0.001f));
                Assert.That(
                    landingLampCapYs[1],
                    Is.EqualTo(storey + WolfMiniConstants.WallHeight - 0.05f * WolfMiniConstants.WorldScale).Within(0.001f));

                // The core is not registered as an atrium and creates no
                // secondary room-perimeter lighting/railing rig.
                Assert.That(FindDescendant(root.transform, "atrium lower fill 02"), Is.Null);
                Assert.That(FindDescendant(root.transform, "atrium floor reflection 02"), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AtriumBuildSkipsCeilingLampsInsideVoid()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                Assert.That(FindDescendant(root.transform, "chandelier cap 124,110"), Is.Null);
                Assert.That(FindDescendant(root.transform, "chandelier bulb 124,110"), Is.Null);
                Assert.That(FindDescendant(root.transform, "chandelier cap 106,110"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "chandelier cap 142,110"), Is.Not.Null);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AtriumBuildsSlabBandsOnBothGalleryTiers()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                MeshFilter geometry = FindDescendant(root.transform, "Level Geometry")?.GetComponent<MeshFilter>();
                Assert.That(geometry, Is.Not.Null);

                float cell = WolfMiniConstants.CellSize;
                float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;

                // East atrium edge, away from the hall stair: the void shows
                // the slab band on the middle floor and on the top gallery.
                float eastEdgeX = 39 * cell;
                float zMin = 28 * cell;
                float zMax = 33 * cell;

                Assert.That(
                    HasVerticalQuad(geometry.sharedMesh, eastEdgeX, zMin, zMax, -WolfMiniConstants.FloorSlabThickness, 0f),
                    Is.True);
                Assert.That(
                    HasVerticalQuad(geometry.sharedMesh, eastEdgeX, zMin, zMax, storey - WolfMiniConstants.FloorSlabThickness, storey),
                    Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AtriumDoesNotBuildSlabBandAcrossHallStairMouth()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                MeshFilter geometry = FindDescendant(root.transform, "Level Geometry")?.GetComponent<MeshFilter>();
                Assert.That(geometry, Is.Not.Null);

                float cell = WolfMiniConstants.CellSize;
                float sharedEdgeX = 31 * cell;
                float mouthZMin = 28 * cell;
                float mouthZMax = 29 * cell;

                Assert.That(
                    HasVerticalQuad(geometry.sharedMesh, sharedEdgeX, mouthZMin, mouthZMax, -WolfMiniConstants.FloorSlabThickness, 0f),
                    Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AtriumBuildsRailingsOnBothGalleryTiers()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                Transform railings = FindDescendant(root.transform, "Atrium Railings");
                Assert.That(railings, Is.Not.Null);
                Assert.That(railings.GetComponent<MeshCollider>(), Is.Not.Null);
                Mesh mesh = railings.GetComponent<MeshFilter>().sharedMesh;

                float cell = WolfMiniConstants.CellSize;
                float storey = WolfMiniConstants.WallHeight + WolfMiniConstants.FloorSlabThickness;
                float halfRail = WolfSectorMeshBuilder.RailingTopRailWidth * 0.5f;

                // East atrium edge, away from the hall stair: an unbroken top
                // rail on the gallery side of the edge, on both gallery tiers.
                float railX = 39 * cell + WolfSectorMeshBuilder.RailingInset;
                float zMin = 28 * cell;
                float zMax = 33 * cell;

                Assert.That(
                    HasHorizontalQuad(mesh, WolfSectorMeshBuilder.RailingGuardHeight, railX - halfRail, railX + halfRail, zMin, zMax),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(mesh, storey + WolfSectorMeshBuilder.RailingGuardHeight, railX - halfRail, railX + halfRail, zMin, zMax),
                    Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AtriumRailingSkipsHallStairMouthButGuardsThePit()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                Mesh mesh = FindDescendant(root.transform, "Atrium Railings").GetComponent<MeshFilter>().sharedMesh;

                float cell = WolfMiniConstants.CellSize;
                float guardY = WolfSectorMeshBuilder.RailingGuardHeight;
                float inset = WolfSectorMeshBuilder.RailingInset;
                float halfRail = WolfSectorMeshBuilder.RailingTopRailWidth * 0.5f;

                // West atrium edge on the middle tier: the rail stops at the
                // hall stair mouth instead of hanging across the open shaft.
                float railWestX = 31 * cell - inset;
                Assert.That(
                    HasHorizontalQuad(mesh, guardY, railWestX - halfRail, railWestX + halfRail, 29 * cell, 33 * cell),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(mesh, guardY, railWestX - halfRail, railWestX + halfRail, 28 * cell, 33 * cell),
                    Is.False);

                // Both long sides of the stair pit are guarded at gallery
                // level; the head end stays open as the stair entry.
                float southRailZ = 28 * cell - inset;
                float northRailZ = 29 * cell + inset;
                Assert.That(
                    HasHorizontalQuad(mesh, guardY, 28 * cell, 31 * cell, southRailZ - halfRail, southRailZ + halfRail),
                    Is.True);
                Assert.That(
                    HasHorizontalQuad(mesh, guardY, 28 * cell, 31 * cell, northRailZ - halfRail, northRailZ + halfRail),
                    Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Full3DMaterialLibraryKeepsTargetLookLightingMaterials()
        {
            WolfFull3DMaterialLibrary library = AssetDatabase.LoadAssetAtPath<WolfFull3DMaterialLibrary>(
                "Assets/WolfMini/Data/WolfFull3DMaterialLibrary.asset");

            Assert.That(library, Is.Not.Null);
            Assert.That(library.LampGlowMaterial, Is.Not.Null);
            Assert.That(library.CeilingSpillWarmMaterial, Is.Not.Null);
            Assert.That(library.CeilingSpillCoolMaterial, Is.Not.Null);
            Assert.That(library.LampFloorReflectionWarmMaterial, Is.Not.Null);
            Assert.That(library.LampFloorReflectionCoolMaterial, Is.Not.Null);
            Assert.That(library.LampWallReflectionWarmMaterial, Is.Not.Null);
            Assert.That(library.LampWallReflectionCoolMaterial, Is.Not.Null);

            // RailMaterial falls back to a generated grey when unassigned, so
            // assert the target-look asset itself is wired up.
            Assert.That(library.RailMaterial.name, Is.EqualTo("RailMetal_Target"));
        }

        [Test]
        public void AtriumBuildAddsTargetLookLightingRig()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                Assert.That(FindDescendant(root.transform, "Atrium Lighting"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "atrium floor reflection 01"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "atrium lower fill 01"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "atrium vertical glow 01"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "atrium upper fill 01"), Is.Not.Null);

                Assert.That(HasLight(root, "atrium lower fill 01", LightShadows.Soft), Is.True);
                Assert.That(HasLight(root, "atrium upper fill 01", LightShadows.Soft), Is.True);
                Assert.That(HasLightNameContaining(root, "chandelier light ", LightShadows.Soft), Is.True);
                Assert.That(HasLightNameContaining(root, "ceiling bounce", LightShadows.None), Is.True);
                Assert.That(HasRendererNameContaining(root, "floor reflection"), Is.True);
                Assert.That(HasRendererNameContaining(root, "wall reflection"), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ClassicStairCoresBuildAtriumInspiredCeilingAndWallLighting()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                Assert.That(FindDescendant(root.transform, "Classic Stair Core Lighting"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "S6_ClassicCore lighting"), Is.Not.Null);
                Assert.That(FindDescendant(root.transform, "S5_ClassicCore lighting"), Is.Not.Null);

                int downlights = 0;
                int downlightBounces = 0;
                int sconces = 0;
                int sconceBounces = 0;
                int landingFills = 0;
                int vestibuleFills = 0;
                int ceilingOmnis = 0;
                int ceilingUplights = 0;
                foreach (Light light in root.GetComponentsInChildren<Light>(true))
                {
                    if (light.name.StartsWith("Classic stair downlight light "))
                    {
                        downlights++;
                        Assert.That(light.type, Is.EqualTo(LightType.Spot));
                    }
                    else if (light.name.StartsWith("Classic stair downlight bounce "))
                    {
                        downlightBounces++;
                    }
                    else if (light.name.Contains("Classic stair sconce") && light.name.Contains(" light "))
                    {
                        sconces++;
                        Assert.That(light.type, Is.EqualTo(LightType.Spot));
                    }
                    else if (light.name.Contains("Classic stair sconce") && light.name.Contains(" bounce "))
                    {
                        sconceBounces++;
                    }
                    else if (light.name.Contains(" landing fill"))
                    {
                        landingFills++;
                    }
                    else if (light.name.Contains(" vestibule fill "))
                    {
                        vestibuleFills++;
                    }
                    else if (light.name.StartsWith("Bright stair omni ") && light.name.Contains("ClassicCore"))
                    {
                        ceilingOmnis++;
                        Assert.That(light.intensity, Is.GreaterThanOrEqualTo(5f));
                    }
                    else if (light.name.StartsWith("Bright stair ceiling uplight ") && light.name.Contains("ClassicCore"))
                    {
                        ceilingUplights++;
                        Assert.That(light.intensity, Is.GreaterThanOrEqualTo(9f));
                        Assert.That(Vector3.Dot(light.transform.forward, Vector3.up), Is.GreaterThan(0.99f));
                    }
                }

                // Per core: six recessed ceiling lights, six wall sconces,
                // two landing fills and three storey-vestibule fills.
                Assert.That(downlights, Is.EqualTo(12));
                Assert.That(downlightBounces, Is.EqualTo(12));
                Assert.That(sconces, Is.EqualTo(12));
                Assert.That(sconceBounces, Is.EqualTo(12));
                Assert.That(landingFills, Is.EqualTo(4));
                Assert.That(vestibuleFills, Is.EqualTo(6));
                Assert.That(ceilingOmnis, Is.EqualTo(12));
                Assert.That(ceilingUplights, Is.EqualTo(12));
                Assert.That(HasRendererNameContaining(root, "Classic stair downlight ceiling spill"), Is.True);
                Assert.That(HasRendererNameContaining(root, "Classic stair sconce S6_ClassicCore wall reflection"), Is.True);
                Assert.That(HasRendererNameContaining(root, "Bright stair ceiling wash S6_ClassicCore"), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void GuardedScissorStairwellBuildsBrightThreeStoreyLighting()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                Assert.That(FindDescendant(root.transform, "Guarded Stairwell Lighting"), Is.Not.Null);

                int ceilingOmnis = 0;
                int ceilingUplights = 0;
                int roomFills = 0;
                int sconces = 0;
                int sconceBounces = 0;
                foreach (Light light in root.GetComponentsInChildren<Light>(true))
                {
                    if (light.name.StartsWith("Bright stair omni guarded stair"))
                    {
                        ceilingOmnis++;
                        Assert.That(light.intensity, Is.GreaterThanOrEqualTo(5f));
                    }
                    else if (light.name.StartsWith("Bright stair ceiling uplight guarded stair"))
                    {
                        ceilingUplights++;
                        Assert.That(light.type, Is.EqualTo(LightType.Spot));
                        Assert.That(light.intensity, Is.GreaterThanOrEqualTo(9f));
                        Assert.That(Vector3.Dot(light.transform.forward, Vector3.up), Is.GreaterThan(0.99f));
                    }
                    else if (light.name.StartsWith("guarded stair room fill "))
                    {
                        roomFills++;
                        Assert.That(light.intensity, Is.GreaterThanOrEqualTo(4f));
                    }
                    else if (light.name.Contains("Guarded stair sconce") && light.name.Contains(" light "))
                    {
                        sconces++;
                        Assert.That(light.type, Is.EqualTo(LightType.Spot));
                        Assert.That(light.intensity, Is.GreaterThanOrEqualTo(4.5f));
                    }
                    else if (light.name.Contains("Guarded stair sconce") && light.name.Contains(" bounce "))
                    {
                        sconceBounces++;
                    }
                }

                // Two ceiling positions on each of the three storeys, one
                // broad room fill per storey and two sconces per flight.
                Assert.That(ceilingOmnis, Is.EqualTo(6));
                Assert.That(ceilingUplights, Is.EqualTo(6));
                Assert.That(roomFills, Is.EqualTo(3));
                Assert.That(sconces, Is.EqualTo(4));
                Assert.That(sconceBounces, Is.EqualTo(4));
                Assert.That(HasRendererNameContaining(root, "Bright stair ceiling wash guarded stair"), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RebuildingSectorKeepsExactlyOneGeneratedRoot()
        {
            GameObject root = BuildConvertedSector();
            try
            {
                WolfSectorMeshBuilder builder = root.GetComponent<WolfSectorMeshBuilder>();
                builder.Build();

                Assert.That(root.GetComponentsInChildren<GeneratedLevelRoot>(true), Has.Length.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private GameObject BuildConvertedSector()
        {
            WolfSectorLevelConverter.AddStackedStoreysWithStairwells(sector);

            GameObject root = new GameObject("WolfSectorLevelTests Root");
            var builder = root.AddComponent<WolfSectorMeshBuilder>();
            builder.BuildOnStart = false;
            builder.Definition = sector;
            builder.MaterialLibrary = AssetDatabase.LoadAssetAtPath<WolfFull3DMaterialLibrary>(
                "Assets/WolfMini/Data/WolfFull3DMaterialLibrary.asset");
            Assert.That(builder.MaterialLibrary, Is.Not.Null);

            builder.Build();
            return root;
        }

        private static Transform FindDescendant(Transform root, string name)
        {
            if (root.name == name)
            {
                return root;
            }

            foreach (Transform child in root)
            {
                Transform found = FindDescendant(child, name);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static bool HasLight(GameObject root, string name, LightShadows shadows)
        {
            foreach (Light light in root.GetComponentsInChildren<Light>(true))
            {
                if (light.name == name && light.shadows == shadows)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasLightNameContaining(GameObject root, string token, LightShadows shadows)
        {
            foreach (Light light in root.GetComponentsInChildren<Light>(true))
            {
                if (light.name.Contains(token) && light.shadows == shadows)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasRendererNameContaining(GameObject root, string token)
        {
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.name.Contains(token))
                {
                    return true;
                }
            }

            return false;
        }

        private static void AssertRect(Rect actual, Rect expected)
        {
            Assert.That(actual.xMin, Is.EqualTo(expected.xMin).Within(0.001f));
            Assert.That(actual.xMax, Is.EqualTo(expected.xMax).Within(0.001f));
            Assert.That(actual.yMin, Is.EqualTo(expected.yMin).Within(0.001f));
            Assert.That(actual.yMax, Is.EqualTo(expected.yMax).Within(0.001f));
        }

        private static void AssertVector3(Vector3 actual, Vector3 expected)
        {
            Assert.That(actual.x, Is.EqualTo(expected.x).Within(0.001f));
            Assert.That(actual.y, Is.EqualTo(expected.y).Within(0.001f));
            Assert.That(actual.z, Is.EqualTo(expected.z).Within(0.001f));
        }

        private static bool HasHorizontalQuad(Mesh mesh, float y, float xMin, float xMax, float zMin, float zMax)
        {
            const float eps = 0.001f;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i + 3 < vertices.Length; i += 4)
            {
                if (Mathf.Abs(vertices[i].y - y) > eps ||
                    Mathf.Abs(vertices[i + 1].y - y) > eps ||
                    Mathf.Abs(vertices[i + 2].y - y) > eps ||
                    Mathf.Abs(vertices[i + 3].y - y) > eps)
                {
                    continue;
                }

                float quadXMin = Mathf.Min(vertices[i].x, vertices[i + 1].x, vertices[i + 2].x, vertices[i + 3].x);
                float quadXMax = Mathf.Max(vertices[i].x, vertices[i + 1].x, vertices[i + 2].x, vertices[i + 3].x);
                float quadZMin = Mathf.Min(vertices[i].z, vertices[i + 1].z, vertices[i + 2].z, vertices[i + 3].z);
                float quadZMax = Mathf.Max(vertices[i].z, vertices[i + 1].z, vertices[i + 2].z, vertices[i + 3].z);

                if (Mathf.Abs(quadXMin - xMin) <= eps &&
                    Mathf.Abs(quadXMax - xMax) <= eps &&
                    Mathf.Abs(quadZMin - zMin) <= eps &&
                    Mathf.Abs(quadZMax - zMax) <= eps)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasVerticalQuad(Mesh mesh, float x, float zMin, float zMax, float yMin, float yMax)
        {
            const float eps = 0.001f;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i + 3 < vertices.Length; i += 4)
            {
                if (Mathf.Abs(vertices[i].x - x) > eps ||
                    Mathf.Abs(vertices[i + 1].x - x) > eps ||
                    Mathf.Abs(vertices[i + 2].x - x) > eps ||
                    Mathf.Abs(vertices[i + 3].x - x) > eps)
                {
                    continue;
                }

                float quadZMin = Mathf.Min(vertices[i].z, vertices[i + 1].z, vertices[i + 2].z, vertices[i + 3].z);
                float quadZMax = Mathf.Max(vertices[i].z, vertices[i + 1].z, vertices[i + 2].z, vertices[i + 3].z);
                float quadYMin = Mathf.Min(vertices[i].y, vertices[i + 1].y, vertices[i + 2].y, vertices[i + 3].y);
                float quadYMax = Mathf.Max(vertices[i].y, vertices[i + 1].y, vertices[i + 2].y, vertices[i + 3].y);

                if (Mathf.Abs(quadZMin - zMin) <= eps &&
                    Mathf.Abs(quadZMax - zMax) <= eps &&
                    Mathf.Abs(quadYMin - yMin) <= eps &&
                    Mathf.Abs(quadYMax - yMax) <= eps)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasVerticalZQuad(Mesh mesh, float z, float xMin, float xMax, float yMin, float yMax)
        {
            const float eps = 0.001f;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i + 3 < vertices.Length; i += 4)
            {
                if (Mathf.Abs(vertices[i].z - z) > eps ||
                    Mathf.Abs(vertices[i + 1].z - z) > eps ||
                    Mathf.Abs(vertices[i + 2].z - z) > eps ||
                    Mathf.Abs(vertices[i + 3].z - z) > eps)
                {
                    continue;
                }

                float quadXMin = Mathf.Min(vertices[i].x, vertices[i + 1].x, vertices[i + 2].x, vertices[i + 3].x);
                float quadXMax = Mathf.Max(vertices[i].x, vertices[i + 1].x, vertices[i + 2].x, vertices[i + 3].x);
                float quadYMin = Mathf.Min(vertices[i].y, vertices[i + 1].y, vertices[i + 2].y, vertices[i + 3].y);
                float quadYMax = Mathf.Max(vertices[i].y, vertices[i + 1].y, vertices[i + 2].y, vertices[i + 3].y);

                if (Mathf.Abs(quadXMin - xMin) <= eps &&
                    Mathf.Abs(quadXMax - xMax) <= eps &&
                    Mathf.Abs(quadYMin - yMin) <= eps &&
                    Mathf.Abs(quadYMax - yMax) <= eps)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
