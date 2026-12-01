using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private struct OsmEditRoadAsset
        {
            public Entity Prefab;
            public string Name;
            public string Highway;
            public string Service;
            public string Surface;
            public bool OneWay;
            public bool Backward;
            public int? Lanes;
            public double? Speed;
            public float Width;
        }

        private List<OsmEditRoadAsset> ReadOsmRoadAssets()
        {
            var assets = new List<OsmEditRoadAsset>();
            PrefabSystem prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            using (NativeArray<Entity> entities = RoadPrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity prefab in entities)
                {
                    if (IsLocked(prefab) || !IsPlaceableNetworkPrefab(prefab))
                    {
                        continue;
                    }
                    string direction = CityOsmRoadTags.PrefabDirection(EntityManager.GetComponentData<RoadData>(prefab).m_Flags);
                    RoadPrefabFacts facts = ReadRoadPrefabFacts(prefab, prefabs);
                    var tags = CityOsmRoadTags.Classify(facts.RoadClass, OsmRoadPrefabId(prefab, prefabs));
                    assets.Add(new OsmEditRoadAsset
                    {
                        Prefab = prefab,
                        Name = PrefabDisplayName(prefabs, prefab),
                        Highway = tags.Highway,
                        Service = tags.Service,
                        Surface = tags.Surface,
                        OneWay = OsmOneWay(direction),
                        Backward = direction == "-1",
                        Lanes = facts.CarLanes,
                        Speed = facts.SpeedKmh,
                        Width = NativeRoadWidthM(prefab),
                    });
                }
            }
            return assets;
        }

        private Entity ResolveOsmRoad(ref List<OsmEditRoadAsset> assets, OsmWay original, OsmWay way, Entity existing, out bool reverse)
        {
            string requested = CityOsm.Tag(way, "airimayor:prefab");
            string highway = CityOsm.Tag(way, "highway");
            string service = CityOsm.Tag(way, "service");
            if (service != null && (highway != "service" || service != "alley"))
                throw new FormatException($"Way {way.Id} can use service=alley with highway=service.");
            string surface = CityOsm.Tag(way, "surface");
            string oneway = CityOsm.Tag(way, "oneway");
            bool backward = oneway == "-1" || oneway == "reverse";
            bool directional = backward || oneway == "yes" || oneway == "true" || oneway == "1"
                || (oneway == null && (highway == "motorway" || highway == "motorway_link"));
            if (!directional && oneway != null && oneway != "no" && oneway != "0" && oneway != "false")
            {
                throw new FormatException($"Way {way.Id} needs an ordinary yes, no or -1 travel direction.");
            }

            Entity existingPrefab = existing == Entity.Null ? Entity.Null : EntityManager.GetComponentData<PrefabRef>(existing).m_Prefab;
            string[] selection = { "airimayor:prefab", "highway", "lanes", "maxspeed", "width", "oneway", "service", "surface" };
            if (existingPrefab != Entity.Null && selection.All(key => CityOsm.Tag(original, key) == CityOsm.Tag(way, key)))
            {
                reverse = false;
                return existingPrefab;
            }

            string category = OsmRoadCategory(highway);
            float? width = OsmPositiveNumber(way, "width");
            float? speed = OsmPositiveNumber(way, "maxspeed");
            float? lanes = OsmPositiveNumber(way, "lanes");
            if (lanes.HasValue && lanes != math.floor(lanes.Value))
            {
                throw new FormatException($"Way {way.Id} needs a whole lane count.");
            }
            bool samePin = original != null && requested == CityOsm.Tag(original, "airimayor:prefab");
            assets ??= ReadOsmRoadAssets();
            var choices = assets.Where(a => (requested == null || samePin || a.Name == requested)
                && (category == null || a.Highway == category)
                && (service == null || a.Service == service)
                && (surface == null || a.Surface == surface)
                && a.OneWay == directional
                && (lanes == null || a.Lanes == lanes)
                && (speed == null || a.Speed == speed)
                && (width == null || math.abs(a.Width - width.Value) < 0.1f)
                && (a.Lanes != 0 || category == "pedestrian"));
            OsmEditRoadAsset best = choices.OrderBy(a => a.Prefab == existingPrefab ? 0 : 1)
                .ThenBy(a => a.Width).ThenBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault();
            if (best.Prefab == Entity.Null)
            {
                throw new FormatException($"No unlocked road asset matches way {way.Id}. Choose a listed road prefab and matching road tags.");
            }
            reverse = best.OneWay && backward != best.Backward;
            return best.Prefab;
        }

        private static string OsmRoadCategory(string highway)
        {
            switch (highway)
            {
                case "motorway":
                case "motorway_link": return "motorway";
                case "trunk":
                case "trunk_link":
                case "primary":
                case "primary_link": return "primary";
                case "secondary":
                case "secondary_link": return "secondary";
                case "tertiary":
                case "tertiary_link":
                case "unclassified":
                case "living_street":
                case "residential": return "residential";
                case "service": return "service";
                case "pedestrian": return "pedestrian";
                case "road": return null;
                default: throw new FormatException($"The city has no road class for highway={highway}.");
            }
        }

        private static float? OsmPositiveNumber(OsmWay way, string key)
        {
            string raw = CityOsm.Tag(way, key);
            if (raw == null) return null;
            if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float number)
                || !math.isfinite(number) || number <= 0f)
            {
                throw new FormatException($"Way {way.Id} needs a positive numeric {key} value.");
            }
            return number;
        }

        private OsmBuildingPlacement ResolveOsmBuilding(OsmWay original, OsmWay way, Entity existing, CityOsmBuilding building,
            float2? entrance, IReadOnlyList<(long Way, Entity Edge, Bezier4x2 Centerline, float HalfWidth)> streets, ref TerrainHeightData terrain)
        {
            string requested = CityOsm.Tag(way, "airimayor:prefab");
            string oldPrefab = CityOsm.Tag(original, "airimayor:prefab");
            string amenity = CityOsm.Tag(way, "amenity");
            string frontage = CityOsm.Tag(way, CityOsm.FrontageTag);
            long? street = null;
            if (frontage != null)
            {
                if (!long.TryParse(frontage, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                    throw new FormatException($"Building {way.Id} needs a street way ID in {CityOsm.FrontageTag}.");
                street = id;
            }
            if (amenity != null && !CityOsm.BuildingHasAmenityTag(amenity))
            {
                throw new FormatException($"Building {way.Id} cannot represent amenity={amenity}.");
            }
            var existingPrefab = existing == Entity.Null ? Entity.Null : EntityManager.GetComponentData<PrefabRef>(existing).m_Prefab;
            Entity prefab = Entity.Null;
            quaternion rotation;
            float3 position;
            Entity frontEdge = Entity.Null;
            bool retained = building.Position.HasValue && building.Rotation.HasValue && existingPrefab != Entity.Null
                && oldPrefab == requested
                && CityOsm.Tag(original, "building") == building.Building && CityOsm.Tag(original, "amenity") == amenity;
            if (retained)
            {
                prefab = existingPrefab;
                position = building.Position.Value;
                var asset = EntityManager.GetComponentData<BuildingData>(prefab);
                float2 size = (float2)asset.m_LotSize * Game.Zones.ZoneUtils.CELL_SIZE;
                if ((street.HasValue && !HasOsmRoadFacingLot(asset.m_Flags)) ||
                    !TryOrientOsmLot((position, building.Rotation.Value, size), size, entrance, street, false, streets,
                    out rotation, out frontEdge))
                    throw new FormatException($"Building {way.Id}'s lot cannot face the requested entrance or street with its asset.");
            }
            else
            {
                var pose = CityOsmEdit.LotPose(building);
                position = pose.Position;
                rotation = pose.Rotation;
                string best = null;
                var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
                using (NativeArray<Entity> candidates = BuildingPrefabQuery.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity candidate in candidates)
                    {
                        if (IsLocked(candidate) || !IsIndependentBuildingPrefab(candidate)) continue;
                        string name = PrefabDisplayName(prefabs, candidate);
                        if (requested != null && requested != oldPrefab && requested != name) continue;
                        string kind = OsmBuildingKind(candidate);
                        if (amenity != null && kind != amenity) continue;
                        bool apartment = building.Building == "apartments" && kind == "residential";
                        bool retail = building.Building == "retail" && kind == "commercial";
                        bool civic = amenity != null && (building.Building == "civic" || building.Building == "public");
                        if (building.Building != "yes" && building.Building != kind && !apartment && !retail && !civic) continue;
                        var asset = EntityManager.GetComponentData<BuildingData>(candidate);
                        bool hasRoadFacingLot = HasOsmRoadFacingLot(asset.m_Flags);
                        if (street.HasValue && !hasRoadFacingLot) continue;
                        float2 size = (float2)asset.m_LotSize * Game.Zones.ZoneUtils.CELL_SIZE;
                        if (candidate != existingPrefab && best != null && string.CompareOrdinal(best, name) <= 0) continue;
                        bool roadFacing = existing == Entity.Null && hasRoadFacingLot && (asset.m_Flags & BuildingFlags.RequireRoad) != 0;
                        if (!TryOrientOsmLot(pose, size, entrance, street, roadFacing, streets,
                            out quaternion facing, out Entity edge)) continue;
                        prefab = candidate;
                        best = name;
                        rotation = facing;
                        frontEdge = edge;
                        if (candidate == existingPrefab || (requested != null && requested != oldPrefab)) break;
                    }
                }
                if (prefab == Entity.Null)
                {
                    string facing = street.HasValue || entrance.HasValue ? " and requested frontage" : "";
                    throw new FormatException($"No unlocked {building.Building} asset fits building {way.Id}'s {pose.Size.x:F1} by {pose.Size.y:F1} m lot{facing}.");
                }
                if (!math.isfinite(position.y)) position.y = TerrainUtils.SampleHeight(ref terrain, position);
                var lot = (float2)EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize * Game.Zones.ZoneUtils.CELL_SIZE;
                var placed = CityOsm.Corners(position, rotation, lot);
                foreach (float3 point in building.Footprint)
                {
                    if (!placed.Any(corner => math.distance(corner.xz, point.xz) <= 0.1f
                        && (!math.isfinite(point.y) || math.abs(corner.y - point.y) <= 0.1f)))
                    {
                        throw new FormatException($"Building {way.Id} has a footprint that its asset cannot realize.");
                    }
                }
            }
            return new OsmBuildingPlacement
            {
                Kind = OsmKind.Way, WayId = way.Id, Original = existing, Prefab = prefab,
                Position = position, Rotation = rotation, Name = OsmRequestedName(original, way),
                FrontageWay = street, FrontageEdge = frontEdge,
            };
        }

        private List<(long Way, Entity Edge, Bezier4x2 Centerline, float HalfWidth)> ReadOsmBuildingStreets(OsmDocument before,
            CityOsmGeometry target, Dictionary<long, (Entity Prefab, bool Reverse)> changedRoadAssets)
        {
            var streets = new List<(long, Entity, Bezier4x2, float)>();
            foreach (CityOsmRoad road in target.Roads)
            {
                OsmWay way = target.Document.Ways[road.Id];
                if (road.Highway == null || OsmRoadGrade(way) != MapGrade.Ground) continue;
                Entity edge = Entity.Null;
                Entity prefab;
                if (changedRoadAssets.TryGetValue(road.Id, out var changed)) prefab = changed.Prefab;
                else
                {
                    edge = OsmOriginal(before.Ways[road.Id]);
                    if (!EntityManager.HasBuffer<Game.Buildings.ConnectedBuilding>(edge)) continue;
                    prefab = EntityManager.GetComponentData<PrefabRef>(edge).m_Prefab;
                }
                if (!EntityManager.HasComponent<RoadData>(prefab)) continue;
                float width = edge != Entity.Null && EntityManager.TryGetComponent<Composition>(edge, out var composition) &&
                    EntityManager.TryGetComponent<NetCompositionData>(composition.m_Edge, out var data)
                    ? data.m_Width : NativeRoadWidthM(prefab);
                foreach (RoadPath path in road.Sections.SelectMany(section => section.Curves))
                    streets.Add((road.Id, edge, new Bezier4x2(path.A.xz, path.B.xz, path.C.xz, path.D.xz), width * 0.5f));
            }
            return streets;
        }

        private static bool TryOrientOsmLot((float3 Position, quaternion Rotation, float2 Size) lot, float2 assetSize,
            float2? entrance, long? requestedStreet,
            bool roadFacing, IReadOnlyList<(long Way, Entity Edge, Bezier4x2 Centerline, float HalfWidth)> streets,
            out quaternion rotation, out Entity edge)
        {
            quaternion[] candidates = CityOsmEdit.LotRotations(lot.Rotation, lot.Size, assetSize, entrance).ToArray();
            rotation = candidates.FirstOrDefault();
            edge = Entity.Null;
            if (candidates.Length == 0) return false;
            if (!roadFacing && !requestedStreet.HasValue) return true;

            float closest = Game.Buildings.BuildingUtils.MAX_ROAD_CONNECTION_DISTANCE;
            bool hasStreet = false;
            foreach (quaternion candidate in candidates)
            {
                float2 forward = math.normalizesafe(math.forward(candidate).xz);
                float2 face = lot.Position.xz + math.forward(candidate).xz * (assetSize.y * 0.5f);
                foreach (var street in streets)
                {
                    if (requestedStreet.HasValue && street.Way != requestedStreet.Value) continue;
                    float distance = MathUtils.Distance(street.Centerline, face, out float along);
                    float gap = distance - street.HalfWidth;
                    float2 direction = MathUtils.Position(street.Centerline, along) - face;
                    if (gap < -0.5f || gap >= closest || math.dot(direction, forward) < distance * 0.8f) continue;
                    closest = gap;
                    rotation = candidate;
                    edge = street.Edge;
                    hasStreet = true;
                }
            }
            return hasStreet || !requestedStreet.HasValue;
        }

        private float3? ReadOsmBuildingEntrance(Entity entity, Entity prefab, Transform transform)
        {
            var data = EntityManager.GetComponentData<BuildingData>(prefab);
            if (!HasOsmRoadFacingLot(data.m_Flags)) return null;
            Entity edge = EntityManager.GetComponentData<Game.Buildings.Building>(entity).m_RoadEdge;
            if (edge == Entity.Null || !EntityManager.Exists(edge) || EntityManager.HasComponent<Game.Common.Deleted>(edge) ||
                EntityManager.HasComponent<Game.Tools.Temp>(edge))
                return null;
            return Game.Buildings.BuildingUtils.CalculateFrontPosition(transform, data.m_LotSize.y);
        }

        private static bool HasOsmRoadFacingLot(BuildingFlags flags)
        {
            const BuildingFlags centerAccess = BuildingFlags.CanBeOnRoad | BuildingFlags.CanBeOnRoadArea;
            return (flags & BuildingFlags.NoRoadConnection) == 0 &&
                ((flags & centerAccess) == 0 || (flags & BuildingFlags.CanBeRoadSide) != 0);
        }
    }
}
