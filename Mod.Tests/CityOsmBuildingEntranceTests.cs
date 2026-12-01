using System;
using System.Linq;
using Unity.Mathematics;
using Xunit;

namespace CS2MCP
{
    public sealed class CityOsmBuildingEntranceTests
    {
        private static readonly float4 Bounds = new float4(-100f, -100f, 100f, 100f);

        [Theory]
        [InlineData("main")]
        [InlineData("home")]
        [InlineData("yes")]
        public void An_entrance_node_selects_a_front_without_changing_the_rectangular_lot(string value)
        {
            OsmDocument baseline = new OsmDocument();
            OsmDocument draft = DraftWithEntrance(new float3(-3f, 3f, -8f), value);
            CityOsmGeometry planned = CityOsm.Import(draft);
            CityOsmBuilding building = Assert.Single(planned.Buildings);
            var pose = CityOsmEdit.LotPose(building);
            var assetSize = new float2(24f, 16f);
            quaternion facing = Assert.Single(CityOsmEdit.LotRotations(pose.Rotation, pose.Size, assetSize, building.EntranceFacing));

            Assert.Equal("school", building.Building);
            Assert.Equal(4, building.Footprint.Length);
            Assert.InRange(math.distance(math.forward(facing), new float3(0f, 0f, -1f)), 0f, 0.001f);
            Assert.All(CityOsm.Corners(pose.Position, facing, assetSize), corner =>
                Assert.Contains(building.Footprint, point => math.distance(point, corner) < 0.01f));
            Assert.DoesNotContain(CityOsmEdit.Changes(CityOsm.Import(baseline), planned, Bounds), change => change.Edited is OsmNode);
        }

        [Fact]
        public void A_captured_entrance_round_trips_with_the_native_pose_and_no_edit()
        {
            var building = new CityOsmBuildingSource
            {
                Index = 15,
                Entity = "15:2",
                Prefab = "School",
                Building = "school",
                Position = new float3(8f, 3f, 9f),
                Rotation = quaternion.RotateY(math.PI * 0.5f),
                LotSize = new float2(24f, 16f),
                Entrance = new float3(16f, 3f, 9f),
            };
            OsmDocument captured = CityOsm.Export(Array.Empty<CityOsmRoadSource>(), new[] { building });
            CityOsmGeometry baseline = CityOsm.Import(captured);
            CityOsmGeometry roundTrip = CityOsm.Import(OsmDocument.Read(captured.Write()), captured);
            CityOsmBuilding lot = Assert.Single(roundTrip.Buildings);
            OsmWay ring = Assert.Single(captured.Ways.Values);

            Assert.Equal(ring.NodeIds[3], lot.EntranceId);
            Assert.Equal("yes", captured.Nodes[ring.NodeIds[3]].Tags["entrance"]);
            Assert.Equal(building.Position, lot.Position);
            Assert.Equal(building.Rotation, lot.Rotation);
            Assert.Empty(CityOsmEdit.Changes(baseline, roundTrip, Bounds));
        }

        [Fact]
        public void A_standalone_entrance_cannot_build_a_point_object()
        {
            OsmDocument draft = DraftWithEntrance(new float3(-3f, 3f, -8f), "main");
            OsmWay lot = Assert.Single(draft.Ways.Values);
            draft.Ways.Remove(lot.Id);
            foreach (long id in draft.Nodes.Keys.Where(id => id != -5).ToArray()) draft.Nodes.Remove(id);

            var error = Assert.Throws<FormatException>(() =>
                CityOsmEdit.Changes(CityOsm.Import(new OsmDocument()), CityOsm.Import(draft), Bounds));

            Assert.Contains("building outline", error.Message);
        }

        [Theory]
        [InlineData(-12f, -8f)]
        [InlineData(0f, -9f)]
        public void An_entrance_must_lie_between_lot_corners(float x, float z)
        {
            OsmDocument draft = DraftWithEntrance(new float3(x, 3f, z), "main");

            Assert.Throws<FormatException>(() => CityOsm.Import(draft));
        }

        private static OsmDocument DraftWithEntrance(float3 position, string value)
        {
            var draft = new OsmDocument();
            float3[] corners = CityOsm.Corners(new float3(0f, 3f, 0f), quaternion.identity, new float2(24f, 16f));
            for (int i = 0; i < corners.Length; i++) draft.Put(CityOsm.ToNode(-i - 1, corners[i]));
            OsmNode entrance = CityOsm.ToNode(-5, position);
            entrance.Tags["entrance"] = value;
            draft.Put(entrance);
            var lot = new OsmWay(-1, new long[] { -5, -2, -3, -4, -1, -5 });
            lot.Tags["amenity"] = "school";
            draft.Put(lot);
            return draft;
        }
    }
}
