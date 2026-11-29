using Unity.Mathematics;
using Xunit;

namespace CS2MCP
{
    public sealed class CityOsmFileEditTests
    {
        private static readonly float4 MapBounds = new float4(-7168, -7168, 7168, 7168);

        [Fact]
        public void A_local_edit_preserves_unrelated_native_changes()
        {
            OsmDocument baseline = Map();
            baseline.Put(CityOsm.ToNode(5, new float3(20, 10, 88)));
            AddRoad(baseline, 30, 5, 6, 60, 88);
            OsmDocument draft = baseline.Copy();
            draft.Ways[10].Tags["name"] = "Market Street";
            var edit = new CityOsmFileEdit(baseline, draft, MapBounds);
            OsmDocument current = baseline.Copy();
            current.Ways[20].Tags["name"] = "Existing city change";
            current.Ways[30].Tags["name"] = "Nearby native change";

            Assert.True(edit.Bounds.z < 200f);
            Assert.Null(edit.Conflict(baseline, current));
            OsmDocument applied = edit.Apply(current);
            Assert.Equal("Market Street", applied.Ways[10].Tags["name"]);
            Assert.Equal("Existing city change", applied.Ways[20].Tags["name"]);
            Assert.Equal("Nearby native change", applied.Ways[30].Tags["name"]);
        }

        [Fact]
        public void A_shared_junction_move_covers_both_incident_roads_and_checks_their_native_versions()
        {
            OsmDocument baseline = Map();
            AddRoad(baseline, 30, 2, 5, 700, 80);
            OsmDocument draft = baseline.Copy();
            draft.Put(CityOsm.ToNode(2, new float3(150, 10, 75)));
            var edit = new CityOsmFileEdit(baseline, draft, MapBounds);

            Assert.True(edit.Bounds.z >= 700f);
            OsmDocument current = baseline.Copy();
            current.Ways[30].Tags["airimayor:entity"] = "30:2";
            Assert.Equal("way/30", edit.Conflict(baseline, current));
        }

        [Fact]
        public void A_new_way_checks_for_connections_added_since_the_draft()
        {
            OsmDocument baseline = Map();
            OsmDocument draft = baseline.Copy();
            AddRoad(draft, -10, 2, -1, 150, 110);
            var edit = new CityOsmFileEdit(baseline, draft, MapBounds);

            OsmDocument current = baseline.Copy();
            AddRoad(current, 30, 2, 5, 170, 82);
            Assert.Equal("way/30", edit.Conflict(baseline, current));
        }

        [Fact]
        public void A_new_curve_scope_includes_the_geometry_between_its_endpoints()
        {
            var empty = new OsmDocument();
            OsmDocument draft = empty.Copy();
            draft.Put(CityOsm.ToNode(-1, new float3(100, 0, 100)));
            AddRoad(draft, -10, -1, -2, 400, 100);
            draft.Ways[-10].Tags[CityOsm.CurveTag] = "100,0,100,100,0,550,400,0,550,400,0,100";

            var edit = new CityOsmFileEdit(empty, draft, MapBounds);

            Assert.True(edit.Bounds.w > 435f);
            Assert.Null(edit.Conflict(empty, empty));
            Assert.True(edit.Apply(empty).Ways.ContainsKey(-10));
        }

        [Fact]
        public void Native_layer_numbers_can_differ_across_the_scope_without_changing_a_road_name_edit()
        {
            OsmDocument baseline = Map();
            baseline.Ways[10].Tags["bridge"] = "yes";
            baseline.Ways[10].Tags["layer"] = "2";
            OsmDocument draft = baseline.Copy();
            draft.Ways[10].Tags["name"] = "The Bridge";
            var edit = new CityOsmFileEdit(baseline, draft, MapBounds);
            OsmDocument current = baseline.Copy();
            current.Ways[10].Tags["layer"] = "1";

            Assert.Null(edit.Conflict(baseline, current));
            Assert.Equal("1", edit.Apply(current).Ways[10].Tags["layer"]);
        }

        [Fact]
        public void A_new_zone_checks_existing_zoning_in_its_paint_area()
        {
            OsmDocument baseline = Map();
            OsmDocument draft = baseline.Copy();
            AddZone(draft, -20, -30, 30, 90);
            var edit = new CityOsmFileEdit(baseline, draft, MapBounds);
            OsmDocument current = baseline.Copy();
            AddZone(current, 35, 40, 5800, 5900);
            Assert.Null(edit.Conflict(baseline, current));

            AddZone(current, 36, 50, 36, 95);
            Assert.NotNull(edit.Conflict(baseline, current));
        }

        [Fact]
        public void A_new_route_checks_existing_boarding_points_before_native_pathfinding()
        {
            OsmDocument baseline = Map();
            OsmNode first = CityOsm.ToNode(5, new float3(50, 10, 88));
            first.Tags["public_transport"] = "platform";
            OsmNode second = CityOsm.ToNode(6, new float3(5900, 10, 5900));
            second.Tags["public_transport"] = "platform";
            baseline.Put(first);
            baseline.Put(second);
            OsmDocument draft = baseline.Copy();
            var route = new OsmRelation(-10);
            route.Tags["type"] = "route";
            route.Tags["route"] = "bus";
            route.Members.Add(new OsmMember(OsmKind.Node, 5, "platform"));
            route.Members.Add(new OsmMember(OsmKind.Node, 6, "platform"));
            draft.Put(route);

            var edit = new CityOsmFileEdit(baseline, draft, MapBounds);
            OsmDocument current = baseline.Copy();
            current.Nodes[6].Longitude += 0.001d;

            Assert.Equal("node/6", edit.Conflict(baseline, current));
        }

        [Fact]
        public void Editor_coordinate_rounding_does_not_create_a_full_city_edit()
        {
            OsmDocument baseline = Map();
            OsmDocument draft = baseline.Copy();
            foreach (var node in draft.Nodes.Values)
            {
                node.Latitude = System.Math.Round(node.Latitude, 7);
                node.Longitude = System.Math.Round(node.Longitude, 7);
            }

            Assert.True(new CityOsmFileEdit(baseline, draft, MapBounds).IsEmpty);
        }

        private static OsmDocument Map()
        {
            var document = new OsmDocument();
            document.Put(CityOsm.ToNode(1, new float3(10, 10, 80)));
            document.Put(CityOsm.ToNode(3, new float3(5800, 10, 5900)));
            AddRoad(document, 10, 1, 2, 100, 80);
            AddRoad(document, 20, 3, 4, 6010, 6000);
            return document;
        }

        private static void AddRoad(OsmDocument document, long id, long start, long end, float x, float z)
        {
            document.Put(CityOsm.ToNode(end, new float3(x, 10, z)));
            var road = new OsmWay(id, new[] { start, end });
            road.Tags["highway"] = "residential";
            document.Put(road);
        }

        private static void AddZone(OsmDocument document, long id, long first, float x, float z)
        {
            document.Put(CityOsm.ToNode(first, new float3(x, 0, z)));
            document.Put(CityOsm.ToNode(first + 1, new float3(x + 16, 0, z)));
            document.Put(CityOsm.ToNode(first + 2, new float3(x + 16, 0, z + 16)));
            document.Put(CityOsm.ToNode(first + 3, new float3(x, 0, z + 16)));
            var area = new OsmWay(id, new[] { first, first + 1, first + 2, first + 3, first });
            area.Tags[CityOsmAreas.Zone] = "EU Residential Low";
            document.Put(area);
        }
    }
}
