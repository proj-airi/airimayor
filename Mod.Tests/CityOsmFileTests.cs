using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;
using Xunit;

namespace CS2MCP
{
    public sealed class CityOsmFileTests
    {
        [Theory]
        [InlineData(0.15f, -7.15f)]
        [InlineData(0.9f, -6.3f)]
        public void Roadside_platform_snaps_inside_the_buildable_area_with_footprint_clearance(float radius, float expectedX)
        {
            Bezier4x3 RoadSide(float x) => new Bezier4x3(new float3(x, 20, 0), new float3(x, 20, 10),
                new float3(x, 20, 20), new float3(x, 20, 30));
            var segment = new Segment { m_Left = RoadSide(-8f), m_Right = RoadSide(8f) };
            var road = new NetCompositionData { m_Width = 16f };
            var area = new NetCompositionArea
            {
                m_Flags = NetAreaFlags.Buildable,
                m_Position = new float3(-6f, 0.2f, 0f),
                m_Width = 2.4f,
                m_SnapPosition = new float3(-6.7f, 0f, 0f),
                m_SnapWidth = 1.2f,
            };

            var snap = CityOsmInfrastructure.SnapCurbArea(new float3(-8f, float.NaN, 15f), segment, road, area, radius);
            Assert.True(snap.HasValue);
            Assert.Equal(expectedX, snap.Value.Position.x, 3);
            Assert.Equal(20.2f, snap.Value.Position.y, 3);
            Assert.Equal(15f, snap.Value.Position.z, 3);
            Assert.Null(CityOsmInfrastructure.SnapCurbArea(new float3(-8f, float.NaN, 15f), segment, road, area, 1.3f));

            area.m_Flags |= NetAreaFlags.Invert;
            var inverted = CityOsmInfrastructure.SnapCurbArea(new float3(-8f, float.NaN, 15f), segment, road, area, radius);
            Assert.True(inverted.HasValue);
            Assert.Equal(-1f, math.dot(math.forward(snap.Value.Rotation), math.forward(inverted.Value.Rotation)), 3);
        }

        [Theory]
        [InlineData(0.01f, -0.6f, 0f, true)]
        [InlineData(0.75f, -0.6f, 0f, false)]
        [InlineData(0.01f, -0.6f, math.PI, false)]
        [InlineData(0.01f, -2f, 0f, false)]
        public void Platform_preview_preserves_its_side_and_position_along_the_road(float along, float across, float yaw, bool accepted)
        {
            var requested = new float3(0f, float.NaN, 7f);
            var native = new float3(along, 450f, across);
            Assert.Equal(accepted, CityOsmInfrastructure.MatchesCurbSnap(requested, float3.zero, quaternion.identity,
                native, quaternion.RotateY(yaw)));
        }

        [Fact]
        public void Underground_utilities_select_a_matching_native_prefab_with_buried_depth()
        {
            var line = new Entity { Index = 1, Version = 1 };
            var cable = new Entity { Index = 2, Version = 1 };
            var overheadOnly = new Entity { Index = 3, Version = 1 };
            var pipe = new Entity { Index = 4, Version = 1 };
            var mismatchedLine = new Entity { Index = 5, Version = 1 };
            var assets = new Dictionary<Entity, (TypedNetworkKinds Kinds, Entity Underground, Bounds1 Range)>
            {
                [line] = (TypedNetworkKinds.LowVoltage, cable, new Bounds1(0, 10)),
                [cable] = (TypedNetworkKinds.LowVoltage, Entity.Null, new Bounds1(-50, -10)),
                [overheadOnly] = (TypedNetworkKinds.LowVoltage, Entity.Null, new Bounds1(0, 10)),
                [pipe] = (TypedNetworkKinds.Sewage, Entity.Null, new Bounds1(-50, -10)),
                [mismatchedLine] = (TypedNetworkKinds.LowVoltage, pipe, new Bounds1(0, 10)),
            };
            var route = new OsmWay(-1);
            route.Tags["power"] = "cable";
            var wanted = CityOsmInfrastructure.UtilityKinds(route);

            Assert.Equal(cable, CityOsmInfrastructure.BuriedUtility(line, wanted, asset => assets[asset]));
            Assert.Equal(cable, CityOsmInfrastructure.BuriedUtility(cable, wanted, asset => assets[asset]));
            Assert.Equal(Entity.Null, CityOsmInfrastructure.BuriedUtility(overheadOnly, wanted, asset => assets[asset]));
            Assert.Equal(Entity.Null, CityOsmInfrastructure.BuriedUtility(mismatchedLine, wanted, asset => assets[asset]));
            Assert.Equal(pipe, CityOsmInfrastructure.BuriedUtility(pipe, TypedNetworkKinds.Sewage, asset => assets[asset]));
        }

        [Fact]
        public void Empty_land_has_a_geographic_extent_and_a_revision_specific_to_this_city_and_rectangle()
        {
            var document = new OsmDocument();
            var bounds = new float4(-120, -40, 80, 160);
            CityOsmFile.AddBounds(document, bounds);
            string content = document.Write();
            var header = Assert.Single(OsmDocument.Read(content).Headers);
            Assert.Equal(-40d, (double)header.Attribute("minlat") * CityOsm.LatitudeMeters, 6);
            Assert.Equal(80d, (double)header.Attribute("maxlon") * CityOsm.LongitudeMeters, 6);
            var city = Guid.NewGuid();
            string revision = CityOsmFile.Revision(city, bounds, content);
            Assert.Equal(revision, CityOsmFile.Revision(city, bounds, document.Edit(content).Write()));
            Assert.NotEqual(revision, CityOsmFile.Revision(Guid.NewGuid(), bounds, content));
            Assert.NotEqual(revision, CityOsmFile.Revision(city, bounds + 1, content));
            var withStop = document.Edit("<osmChange version='0.6'><create><node id='-1' lat='0' lon='0'><tag k='highway' v='bus_stop'/></node></create></osmChange>");
            Assert.Equal("bus", CityOsmInfrastructure.PlatformMode(withStop.Nodes[-1]));
            Assert.NotEqual(revision, CityOsmFile.Revision(city, bounds, withStop.Write()));
            Assert.Empty(document.Nodes);
        }

        [Theory]
        [InlineData(0, 0, 1, 1, true)]
        [InlineData(0, 0, 0, 1, false)]
        [InlineData(0, 0, -1, 1, false)]
        [InlineData(0, 0, float.PositiveInfinity, 1, false)]
        public void Coordinate_extents_require_two_ordered_finite_corners(float west, float south, float east, float north, bool valid)
        {
            Assert.Equal(valid, CityOsmFile.ValidBounds(new float4(west, south, east, north)));
        }

        [Fact]
        public void Spatial_read_includes_crossing_curves_and_excludes_empty_corners_of_their_bounding_box()
        {
            var crossing = new Bezier4x2(new float2(-30, 0), new float2(-10, 0), new float2(10, 0), new float2(30, 0));
            var arch = new Bezier4x2(new float2(-30, 0), new float2(-30, 40), new float2(30, 40), new float2(30, 0));
            var atOrigin = new Bounds2(new float2(-1), new float2(1));
            var endJunction = new float2(35, 0);
            Bounds2 readBounds = CityOsmSpatial.NetworkReadBounds(crossing, crossing.a, endJunction);
            Assert.True(CityOsmFile.ValidBounds(new float4(readBounds.min, readBounds.max)));
            Assert.True(MathUtils.Intersect(readBounds, crossing.a));
            Assert.True(MathUtils.Intersect(readBounds, endJunction));
            Assert.True(CityOsmSpatial.Intersects(atOrigin, crossing));
            Assert.False(CityOsmSpatial.Intersects(atOrigin, arch));
            Assert.True(CityOsmSpatial.Intersects(new Bounds2(new float2(-1, 29), new float2(1, 31)), arch));
        }

        [Fact]
        public void Spatial_lookup_reaches_lot_corners_outside_the_indexed_building_geometry()
        {
            var geometry = new Bounds3(new float3(-7.8f, 0f, -3.8f), new float3(7.8f, 5f, 3.8f));
            float extra = CityOsmSpatial.LotOverhang(new float2(8f, 4f), geometry);
            Assert.InRange(extra, 0.2828f, 0.2829f);
            Assert.Equal(0f, CityOsmSpatial.LotOverhang(new float2(3), geometry));
        }

        [Theory]
        [InlineData((int)TypedNetworkKinds.Water)]
        [InlineData((int)TypedNetworkKinds.Sewage)]
        [InlineData((int)(TypedNetworkKinds.Water | TypedNetworkKinds.Sewage))]
        [InlineData((int)TypedNetworkKinds.LowVoltage)]
        public void Underground_networks_keep_their_contents_connections_and_depth(int kinds)
        {
            var utility = (TypedNetworkKinds)kinds;
            var start = new CityOsmJunction { Index = 1, Entity = "1:3", Position = new float3(-20, -10, 0) };
            var end = new CityOsmJunction { Index = 2, Entity = "2:3", Position = new float3(20, -10, 0) };
            var pipe = new CityOsmRoadSource { Index = 9, Entity = "9:3", Prefab = "Buried", Utility = utility,
                Start = start, End = end, Curve = RoadPath.Straight(start.Position, end.Position) };
            OsmDocument file = CityOsm.Export(new[] { pipe }, Array.Empty<CityOsmBuildingSource>());
            var way = Assert.Single(file.Ways.Values);
            Assert.Equal(utility, CityOsmInfrastructure.UtilityKinds(way));
            var course = Assert.Single(Assert.Single(Assert.Single(CityOsm.Import(file).Roads).Sections).Curves);
            Assert.Equal(start.Position, course.A);
            Assert.Equal(end.Position, course.D);
        }
    }
}
