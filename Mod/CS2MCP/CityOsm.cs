using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    internal enum MapGrade
    {
        Ground,
        Tunnel,
        Bridge
    }

    internal struct CityOsmRoadSource
    {
        public int Index;
        public string Entity;
        public string Prefab;
        public string Name;
        public string Highway;
        public string Service;
        public string Surface;
        public Dictionary<string, string> UpgradeTags;
        public TypedNetworkKinds Utility;
        public TypedNetworkKinds Transport;
        public string OneWay;
        public int? Lanes;
        public double? SpeedKmh;
        public float WidthMeters;
        public MapGrade Grade;
        public CityOsmJunction Start;
        public CityOsmJunction End;
        public RoadPath Curve;
    }

    internal struct CityOsmJunction
    {
        public int Index;
        public string Entity;
        public float3 Position;
    }

    internal struct CityOsmBuildingSource
    {
        public int Index;
        public string Entity;
        public string Prefab;
        public string Name;
        public string Building;
        public IReadOnlyList<string> FacilityUpgrades;
        public float3 Position;
        public quaternion Rotation;
        public float2 LotSize;
        public float3? Entrance;
    }

    internal sealed class CityOsmRoad
    {
        public long Id;
        public string Entity;
        public string Prefab;
        public string Highway;
        public string OneWay;
        public string Bridge;
        public string Tunnel;
        public string Layer;
        public readonly List<CityOsmSection> Sections = new List<CityOsmSection>();
    }

    internal sealed class CityOsmSection
    {
        public long StartNode;
        public long EndNode;
        public readonly List<RoadPath> Curves = new List<RoadPath>();
    }

    internal sealed class CityOsmBuilding
    {
        public long Id;
        public string Entity;
        public string Prefab;
        public string Building;
        public float3[] Footprint;
        public float3? Position;
        public quaternion? Rotation;
        public long? EntranceId;
        public float2? EntranceFacing;
    }

    internal sealed class CityOsmGeometry
    {
        internal readonly OsmDocument Document;
        private readonly OsmDocument m_Baseline;
        private readonly Dictionary<long, float3> m_Positions;
        private readonly List<CityOsmRoad> m_Roads = new List<CityOsmRoad>();
        private readonly List<CityOsmBuilding> m_Buildings = new List<CityOsmBuilding>();
        private readonly List<string> m_Unprojected = new List<string>();
        private bool m_Dirty = true;

        internal CityOsmGeometry(OsmDocument document, OsmDocument baseline)
        {
            Document = document.Copy();
            m_Baseline = baseline;
            m_Positions = document.Nodes.Values.ToDictionary(node => node.Id, CityOsm.Position);
            Refresh();
        }

        public IReadOnlyDictionary<long, float3> Positions => m_Positions;
        public IReadOnlyList<CityOsmRoad> Roads { get { Refresh(); return m_Roads; } }
        public IReadOnlyList<CityOsmBuilding> Buildings { get { Refresh(); return m_Buildings; } }
        public IReadOnlyList<string> Unprojected { get { Refresh(); return m_Unprojected; } }

        public void MoveNode(long id, float3 position)
        {
            if (!m_Positions.ContainsKey(id))
            {
                throw new KeyNotFoundException($"Unknown OSM node {id}.");
            }
            if (!math.all(math.isfinite(position.xz)) || float.IsInfinity(position.y))
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }
            m_Positions[id] = position;
            m_Dirty = true;
        }

        public void SetWayTag(long id, string key, string value)
        {
            Dictionary<string, string> tags = Document.Ways[id].Tags;
            if (value == null)
            {
                tags.Remove(key);
            }
            else
            {
                tags[key] = value;
            }
            m_Dirty = true;
        }

        private void Refresh()
        {
            if (!m_Dirty)
            {
                return;
            }
            m_Roads.Clear();
            m_Buildings.Clear();
            m_Unprojected.Clear();
            CityOsm.ProjectWays(Document, m_Baseline, m_Positions, m_Roads, m_Buildings, m_Unprojected);
            m_Dirty = false;
        }
    }

    internal static class CityOsm
    {
        internal const double LongitudeMeters = 111319.49079327358;
        internal const double LatitudeMeters = 110574.27582159436;
        private const float EditorPrecision = 0.012f;
        private const string EntityTag = "airimayor:entity";
        private const string PrefabTag = "airimayor:prefab";
        internal const string CurveTag = "airimayor:curve";
        internal const string EntranceTag = "entrance";
        internal const string FrontageTag = "airimayor:frontage";
        private const string PoseTag = "airimayor:pose";
        private const string EndsTag = "airimayor:ends";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static OsmDocument Export(IEnumerable<CityOsmRoadSource> roads, IEnumerable<CityOsmBuildingSource> buildings, bool assignDeckLayers = true)
        {
            var document = new OsmDocument();
            document.Attributes["upload"] = "never";
            var decks = new List<CityOsmRoadSource>();
            foreach (CityOsmRoadSource road in roads)
            {
                var way = new OsmWay(NativeId(road.Index));
                AddNativeWay(document, way, road.Entity, road.Prefab, road.Name);
                if (CityOsmTransportWays.IsTransport(road.Transport)) CityOsmTransportWays.WriteTags(way, road.Transport);
                else if (road.Utility == TypedNetworkKinds.None)
                {
                    way.Tags["highway"] = road.Highway;
                    if (road.Service != null) way.Tags["service"] = road.Service;
                    if (road.Surface != null) way.Tags["surface"] = road.Surface;
                    if (road.UpgradeTags != null)
                        foreach (var tag in road.UpgradeTags) way.Tags.Add(tag.Key, tag.Value);
                }
                else
                {
                    way.Tags["location"] = "underground";
                    if ((road.Utility & TypedNetworkKinds.LowVoltage) != 0) way.Tags["power"] = "cable";
                    var pipes = road.Utility & (TypedNetworkKinds.Water | TypedNetworkKinds.Sewage);
                    if (pipes != TypedNetworkKinds.None)
                    {
                        way.Tags["man_made"] = "pipeline";
                        way.Tags["substance"] = pipes == TypedNetworkKinds.Water ? "water"
                            : pipes == TypedNetworkKinds.Sewage ? "sewage" : "water;sewage";
                    }
                }
                if (road.Lanes > 0)
                {
                    way.Tags["lanes"] = road.Lanes.Value.ToString(Invariant);
                }
                if (road.SpeedKmh > 0)
                {
                    way.Tags["maxspeed"] = road.SpeedKmh.Value.ToString("R", Invariant);
                }
                if (road.WidthMeters > 0f)
                {
                    way.Tags["width"] = road.WidthMeters.ToString("R", Invariant);
                }
                if (road.OneWay != null)
                {
                    way.Tags["oneway"] = road.OneWay;
                }
                if (road.Grade != MapGrade.Ground)
                {
                    bool bridge = road.Grade == MapGrade.Bridge;
                    way.Tags[bridge ? "bridge" : "tunnel"] = "yes";
                    decks.Add(road);
                }
                RoadPath curve = road.Curve;
                way.Tags[CurveTag] = Pack(curve.A, curve.B, curve.C, curve.D);
                way.Tags[EndsTag] = Pack(road.Start.Position, road.End.Position);
                way.NodeIds.Add(AddJunction(document, road.Start));
                int steps = SampleCount(curve);
                for (int i = 1; i < steps; i++)
                {
                    long id = ShapeId(road.Index, i);
                    document.Nodes.Add(id, ToNode(id, NetworkCourseMath.Point(curve, i / (float)steps)));
                    way.NodeIds.Add(id);
                }
                way.NodeIds.Add(AddJunction(document, road.End));
            }
            if (assignDeckLayers) CityOsmLayers.Assign(document, decks);
            foreach (CityOsmBuildingSource building in buildings)
            {
                var way = new OsmWay(NativeId(building.Index));
                AddNativeWay(document, way, building.Entity, building.Prefab, building.Name);
                way.Tags["building"] = building.Building;
                if (building.FacilityUpgrades != null)
                    foreach (string upgrade in building.FacilityUpgrades)
                        way.Tags[CityOsmFacilityUpgrades.Tag(upgrade)] = "yes";
                if (BuildingHasAmenityTag(building.Building))
                {
                    way.Tags["amenity"] = building.Building;
                }
                way.Tags[PoseTag] = Pack(building.Position.x, building.Position.y, building.Position.z,
                    building.Rotation.value.x, building.Rotation.value.y, building.Rotation.value.z, building.Rotation.value.w,
                    building.LotSize.x, building.LotSize.y);
                float3[] corners = Corners(building.Position, building.Rotation, building.LotSize);
                for (int i = 0; i < corners.Length; i++)
                {
                    long id = ShapeId(building.Index, i);
                    document.Nodes.Add(id, ToNode(id, corners[i]));
                    way.NodeIds.Add(id);
                }
                if (building.Entrance is float3 entrance)
                {
                    long id = ShapeId(building.Index, corners.Length);
                    OsmNode node = ToNode(id, entrance);
                    node.Tags[EntranceTag] = "yes";
                    document.Nodes.Add(id, node);
                    way.NodeIds.Insert(3, id);
                }
                way.NodeIds.Add(way.NodeIds[0]);
            }
            return document;
        }

        internal static bool BuildingHasAmenityTag(string building) => building == "school" || building == "fire_station";

        public static CityOsmGeometry Import(OsmDocument document, OsmDocument baseline = null)
        {
            document.Validate();
            return new CityOsmGeometry(document, baseline);
        }

        public static OsmDocument Export(CityOsmGeometry city)
        {
            OsmDocument result = city.Document.Copy();
            foreach (OsmNode node in result.Nodes.Values)
            {
                float3 original = Position(node);
                float3 current = city.Positions[node.Id];
                if (original.x != current.x)
                {
                    node.Longitude = current.x / LongitudeMeters;
                }
                if (original.z != current.z)
                {
                    node.Latitude = current.z / LatitudeMeters;
                }
                if (!original.y.Equals(current.y))
                {
                    if (float.IsNaN(current.y))
                    {
                        node.Tags.Remove("ele");
                    }
                    else
                    {
                        node.Tags["ele"] = current.y.ToString("R", Invariant);
                    }
                }
            }
            result.Validate();
            return result;
        }

        internal static void ProjectWays(OsmDocument document, OsmDocument baseline, IReadOnlyDictionary<long, float3> positions,
            List<CityOsmRoad> roads, List<CityOsmBuilding> buildings, List<string> unprojected)
        {
            var seen = new HashSet<long>();
            var junctions = new HashSet<long>();
            var entrances = new HashSet<long>();
            foreach (OsmWay way in document.Ways.Values)
            {
                if (!IsLinearWay(way))
                {
                    continue;
                }
                foreach (long id in way.NodeIds)
                {
                    if (!seen.Add(id))
                    {
                        junctions.Add(id);
                    }
                }
            }
            foreach (OsmWay way in document.Ways.Values)
            {
                if (IsLinearWay(way))
                {
                    OsmWay original = null;
                    baseline?.Ways.TryGetValue(way.Id, out original);
                    string curve = Tag(way, CurveTag);
                    bool authored = IsRoad(way) && curve != null &&
                        (baseline == null ? !way.Tags.ContainsKey(EndsTag) : curve != Tag(original, CurveTag));
                    bool moveEndpoints = original != null && Tag(way, EndsTag) == Tag(original, EndsTag) &&
                        way.NodeIds.SequenceEqual(original.NodeIds) &&
                        !way.NodeIds.Skip(1).Take(way.NodeIds.Count - 2).Any(junctions.Contains);
                    roads.Add(ReadRoad(positions, way, junctions, authored, moveEndpoints));
                }
                else if (BuildingKind(way) is string kind
                    && way.NodeIds.Count >= 4 && way.NodeIds[0] == way.NodeIds[way.NodeIds.Count - 1])
                {
                    CityOsmBuilding building = ReadBuilding(document, positions, way, kind);
                    if (building.EntranceId is long entrance && !entrances.Add(entrance))
                        throw new FormatException($"Entrance {entrance} must belong to one building outline.");
                    buildings.Add(building);
                }
                else
                {
                    unprojected.Add("way/" + way.Id);
                }
            }
            foreach (OsmRelation relation in document.Relations.Values)
            {
                unprojected.Add("relation/" + relation.Id);
            }
        }

        internal static bool IsLinearWay(OsmWay way) => IsRoad(way) || IsUtility(way) || CityOsmTransportWays.Kind(way) != TypedNetworkKinds.None;

        private static bool IsRoad(OsmWay way) => way.Tags.ContainsKey("highway") && Tag(way, "area") != "yes";

        internal static bool IsUtility(OsmWay way) => Tag(way, "power") == "cable" || Tag(way, "man_made") == "pipeline";

        internal static bool IsPlatform(OsmNode node) => Tag(node, "public_transport") == "platform" || Tag(node, "highway") == "bus_stop";

        private static string BuildingKind(OsmWay way)
        {
            string building = Tag(way, "building");
            if (building != null) return building == "no" ? null : building;
            string amenity = Tag(way, "amenity");
            return BuildingHasAmenityTag(amenity) ? amenity : null;
        }

        private static CityOsmRoad ReadRoad(IReadOnlyDictionary<long, float3> positions, OsmWay way, HashSet<long> junctions,
            bool authored, bool moveEndpoints)
        {
            var road = new CityOsmRoad
            {
                Id = way.Id,
                Entity = Tag(way, EntityTag),
                Prefab = Tag(way, PrefabTag),
                Highway = Tag(way, "highway"),
                OneWay = Tag(way, "oneway"),
                Bridge = Tag(way, "bridge"),
                Tunnel = Tag(way, "tunnel"),
                Layer = Tag(way, "layer"),
            };
            float3[] points = way.NodeIds.Select(id => positions[id]).ToArray();
            RoadPath native;
            bool hasCurve;
            if (authored)
            {
                native = ReadAuthoredCurve(way, points);
                hasCurve = true;
            }
            else
            {
                hasCurve = MatchesNativeCurve(way, points, moveEndpoints, out native);
            }
            int start = 0;
            int last = points.Length - 1;
            for (int i = 1; i <= last; i++)
            {
                if (i < last && !junctions.Contains(way.NodeIds[i]))
                {
                    continue;
                }
                var section = new CityOsmSection { StartNode = way.NodeIds[start], EndNode = way.NodeIds[i] };
                if (hasCurve)
                {
                    section.Curves.Add(Slice(native, start / (float)last, i / (float)last));
                }
                else
                {
                    for (int j = start; j < i; j++)
                    {
                        section.Curves.Add(RoadPath.Straight(points[j], points[j + 1]));
                    }
                }
                road.Sections.Add(section);
                start = i;
            }
            return road;
        }

        private static RoadPath ReadAuthoredCurve(OsmWay way, float3[] points)
        {
            if (points.Length != 2)
                throw new FormatException($"Way {way.Id} needs exactly two endpoint nodes when writing {CurveTag}.");
            RoadPath course = ParseCurve(way.Tags[CurveTag]);
            float3 start = points[0];
            float3 end = points[1];
            if (math.distance(start.xz, course.A.xz) > EditorPrecision || math.distance(end.xz, course.D.xz) > EditorPrecision)
                throw new FormatException($"Way {way.Id} needs curve endpoints at its OSM nodes.");
            if (!math.isfinite(start.y)) start.y = course.A.y;
            if (!math.isfinite(end.y)) end.y = course.D.y;
            float3 first = course.B;
            float3 second = course.C;
            first.y += start.y - course.A.y;
            second.y += end.y - course.D.y;
            return new RoadPath(start, first, second, end);
        }

        private static RoadPath ParseCurve(string raw)
        {
            float[] data = Unpack(raw, 12, CurveTag);
            return new RoadPath(Vector(data, 0), Vector(data, 3), Vector(data, 6), Vector(data, 9));
        }

        private static bool MatchesNativeCurve(OsmWay way, float3[] points, bool moveEndpoints, out RoadPath curve)
        {
            curve = default;
            if (!way.Tags.TryGetValue(CurveTag, out string raw) || !way.Tags.TryGetValue(EndsTag, out string ends))
            {
                return false;
            }
            curve = ParseCurve(raw);
            int last = points.Length - 1;
            if (last != SampleCount(curve))
            {
                return false;
            }
            float[] junctions = Unpack(ends, 6, EndsTag);
            float3 originalStart = Vector(junctions, 0);
            float3 originalEnd = Vector(junctions, 3);
            for (int i = 1; i < last; i++)
            {
                float3 expected = NetworkCourseMath.Point(curve, i / (float)last);
                if (!(math.distance(points[i], expected) <= EditorPrecision))
                {
                    return false;
                }
            }
            if (math.distance(points[0], originalStart) <= EditorPrecision && math.distance(points[last], originalEnd) <= EditorPrecision)
                return true;
            if (!moveEndpoints || !math.all(math.isfinite(points[0])) || !math.all(math.isfinite(points[last]))) return false;
            float3 startDelta = points[0] - originalStart;
            float3 endDelta = points[last] - originalEnd;
            curve = new RoadPath(curve.A + startDelta, curve.B + startDelta, curve.C + endDelta, curve.D + endDelta);
            return true;
        }

        private static RoadPath Slice(RoadPath curve, float start, float end)
        {
            if (start == 0f && end == 1f)
            {
                return curve;
            }
            float3 a = NetworkCourseMath.Point(curve, start);
            float3 d = NetworkCourseMath.Point(curve, end);
            float3 ab = curve.B - curve.A;
            float3 bc = curve.C - curve.B;
            float3 cd = curve.D - curve.C;
            float3 b = a + (end - start) * math.lerp(math.lerp(ab, bc, start), math.lerp(bc, cd, start), start);
            float3 c = d - (end - start) * math.lerp(math.lerp(ab, bc, end), math.lerp(bc, cd, end), end);
            return new RoadPath(a, b, c, d);
        }

        private static CityOsmBuilding ReadBuilding(OsmDocument document, IReadOnlyDictionary<long, float3> positions, OsmWay way, string kind)
        {
            List<long> corners = way.NodeIds.Take(way.NodeIds.Count - 1).ToList();
            var building = new CityOsmBuilding
            {
                Id = way.Id,
                Building = kind,
                Prefab = Tag(way, PrefabTag),
                Entity = Tag(way, EntityTag),
            };
            long[] entrances = corners.Where(id => document.Nodes[id].Tags.ContainsKey(EntranceTag)).ToArray();
            if (entrances.Length > 0)
            {
                long entrance = entrances[0];
                string tag = Tag(document.Nodes[entrance], EntranceTag);
                if (entrances.Length != 1 || (tag != "main" && tag != "yes" && tag != "home") || corners.Count != 5)
                    throw new FormatException($"Building {way.Id} needs one entrance=main, yes or home between two lot corners.");
                int at = corners.IndexOf(entrance);
                float2 start = positions[corners[(at + corners.Count - 1) % corners.Count]].xz;
                float2 end = positions[corners[(at + 1) % corners.Count]].xz;
                float2 point = positions[entrance].xz;
                float2 edge = end - start;
                float lengthSquared = math.lengthsq(edge);
                float along = math.dot(point - start, edge) / lengthSquared;
                if (lengthSquared < 1f || !(along > 0f && along < 1f) ||
                    math.distance(point, start + along * edge) > EditorPrecision ||
                    math.distance(point, start) <= EditorPrecision || math.distance(point, end) <= EditorPrecision)
                    throw new FormatException($"Entrance {entrance} must sit between the corners of a straight side of building {way.Id}.");
                corners.RemoveAt(at);
                float2 lotCenter = corners.Select(id => positions[id].xz).Aggregate(float2.zero, (sum, next) => sum + next) / 4f;
                float2 normal = math.normalize(new float2(edge.y, -edge.x));
                building.EntranceId = entrance;
                building.EntranceFacing = math.dot(point - lotCenter, normal) > 0f ? normal : -normal;
            }
            building.Footprint = corners.Select(id => positions[id]).ToArray();
            if (building.Footprint.Length != 4 || !way.Tags.TryGetValue(PoseTag, out string original))
            {
                return building;
            }
            float[] data = Unpack(original, 9, PoseTag);
            float3 position = Vector(data, 0);
            quaternion rotation = new quaternion(data[3], data[4], data[5], data[6]);
            var lot = new float2(data[7], data[8]);
            float3[] expected = Corners(position, rotation, lot);
            var points = new float3[4];
            int first = corners.IndexOf(ShapeId(way.Id - 1, 0));
            int second = corners.IndexOf(ShapeId(way.Id - 1, 1));
            int step = (second - first + 4) % 4;
            if (first < 0 || (step != 1 && step != 3))
            {
                return building;
            }
            for (int i = 0; i < 4; i++)
            {
                int index = (first + i * step) % 4;
                if (corners[index] != ShapeId(way.Id - 1, i))
                {
                    return building;
                }
                points[i] = building.Footprint[index];
            }
            if (CornersMatch(points, expected))
            {
                building.Position = position;
                building.Rotation = rotation;
                return building;
            }
            float3 center = (points[0] + points[1] + points[2] + points[3]) / 4f;
            float2 originalRight = expected[1].xz - expected[0].xz;
            float2 editedRight = points[1].xz - points[0].xz;
            float angle = math.atan2(originalRight.y, originalRight.x) - math.atan2(editedRight.y, editedRight.x);
            quaternion editedRotation = math.mul(quaternion.RotateY(angle), rotation);
            if (CornersMatch(points, Corners(center, editedRotation, lot)))
            {
                building.Position = center;
                building.Rotation = editedRotation;
            }
            return building;
        }

        internal static float3[] Corners(float3 position, quaternion rotation, float2 lot)
        {
            float3 right = math.mul(rotation, new float3(lot.x / 2f, 0f, 0f));
            float3 forward = math.mul(rotation, new float3(0f, 0f, lot.y / 2f));
            return new[] { position - right - forward, position + right - forward,
                position + right + forward, position - right + forward };
        }

        private static bool CornersMatch(float3[] actual, float3[] expected)
        {
            for (int i = 0; i < actual.Length; i++)
            {
                if (!(math.distance(actual[i], expected[i]) <= EditorPrecision))
                {
                    return false;
                }
            }
            return true;
        }

        internal static int SampleCount(RoadPath curve)
        {
            float startBend = math.length(curve.A - 2f * curve.B + curve.C);
            float endBend = math.length(curve.B - 2f * curve.C + curve.D);
            const float chordToleranceMeters = 0.25f;
            return math.clamp((int)math.ceil(math.sqrt(0.75f * math.max(startBend, endBend) / chordToleranceMeters)), 1, 128);
        }

        internal static long NativeId(int index) => 1L + index;
        private static long ShapeId(long index, int sample) => (1L << 32) + index * 256L + sample;

        private static long AddJunction(OsmDocument document, CityOsmJunction junction)
        {
            long id = NativeId(junction.Index);
            if (!document.Nodes.ContainsKey(id))
            {
                var node = ToNode(id, junction.Position);
                node.Tags[EntityTag] = junction.Entity;
                document.Nodes.Add(id, node);
            }
            return id;
        }

        private static void AddNativeWay(OsmDocument document, OsmWay way, string entity, string prefab, string name)
        {
            way.Tags[EntityTag] = entity;
            way.Tags[PrefabTag] = prefab;
            if (!string.IsNullOrWhiteSpace(name))
            {
                way.Tags["name"] = name;
            }
            way.Attributes["version"] = "1";
            document.Ways.Add(way.Id, way);
        }

        internal static OsmNode ToNode(long id, float3 position)
        {
            var node = new OsmNode(id, position.z / LatitudeMeters, position.x / LongitudeMeters);
            node.Attributes["version"] = "1";
            node.Tags["ele"] = position.y.ToString("R", Invariant);
            return node;
        }

        internal static float3 Position(OsmNode node)
        {
            float height = node.Tags.TryGetValue("ele", out string raw) && float.TryParse(raw, NumberStyles.Float, Invariant, out float parsed)
                && math.isfinite(parsed) ? parsed : float.NaN;
            return new float3((float)(node.Longitude * LongitudeMeters), height, (float)(node.Latitude * LatitudeMeters));
        }

        internal static string Tag(OsmElement element, string key)
        {
            return element != null && element.Tags.TryGetValue(key, out string value) ? value : null;
        }

        private static string Pack(params float3[] values)
        {
            return Pack(values.SelectMany(value => new[] { value.x, value.y, value.z }).ToArray());
        }

        private static string Pack(params float[] values)
        {
            return string.Join(",", values.Select(value => value.ToString("R", Invariant)));
        }

        private static float[] Unpack(string raw, int count, string tag)
        {
            string[] parts = raw.Split(',');
            if (parts.Length != count)
            {
                throw new FormatException("Invalid " + tag);
            }
            return parts.Select(part => Number(part, tag)).ToArray();
        }

        private static float Number(string text, string tag)
        {
            if (!float.TryParse(text, NumberStyles.Float, Invariant, out float value) || !math.isfinite(value))
            {
                throw new FormatException("Invalid " + tag + " value");
            }
            return value;
        }

        private static float3 Vector(float[] values, int first) => new float3(values[first], values[first + 1], values[first + 2]);
    }
}
