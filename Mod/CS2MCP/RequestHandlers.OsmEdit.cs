using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private delegate BridgeResponse CompleteCityOsmEdit(OsmDocument observed, object realized, object terrain, string error, BridgeErrorKind kind);

        private BridgeResponse ApplyOsmEdit(BridgeRequest request, float4 bounds, OsmDocument before, OsmDocument after,
            bool preview, string terrainRevision, Func<BridgeResponse> checkCurrent, CompleteCityOsmEdit complete)
        {
            OsmTerrainLevel? grade = CityOsmTerrain.Read(before, after, bounds);
            if (grade is OsmTerrainLevel level)
                return ApplyOsmTerrainEdit(request, bounds, before, after, level, preview, terrainRevision, checkCurrent, complete);

            BridgeResponse Review(IReadOnlyList<(OsmBuildingPlacement Placement, Entity Entity)> objects)
            {
                return BridgeResponse.Json(new
                {
                    preview = true,
                    bounds = OsmBounds(bounds),
                    proposedChanges = CityOsmFileEdit.Summary(before, after),
                    facilityUpgrades = ReadOsmUpgradePreviews(before, objects).Take(24).ToArray()
                });
            }

            CityOsmGeometry current = CityOsm.Import(before);
            CityOsmGeometry target = CityOsm.Import(after, before);
            List<CityOsmEditItem> changes = CityOsmEdit.Changes(current, target, bounds);
            if (changes.Count == 0)
            {
                return preview ? Review(Array.Empty<(OsmBuildingPlacement, Entity)>())
                    : complete(before, null, null, null, default);
            }
            var areas = PlanOsmAreas(bounds, before, after, changes);

            var roads = new List<OsmRoadPlacement>();
            var buildings = new List<OsmBuildingPlacement>();
            var additionalPlacements = new List<OsmBuildingPlacement>();
            var deletions = new List<Entity>();
            var routes = new List<OsmTransitEdit>();
            var changedRoadAssets = new Dictionary<long, (Entity Prefab, bool Reverse)>();
            List<OsmEditRoadAsset> assets = null;
            TerrainHeightData terrain = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
            var elevations = new Dictionary<long, float>();
            foreach (CityOsmEditItem change in changes)
            {
                if (!(change.Edited is OsmWay way) || !CityOsm.IsLinearWay(way))
                {
                    continue;
                }
                var oldWay = (OsmWay)change.Original;
                Entity original = OsmOriginal(oldWay);
                Entity prefab;
                bool reverse = false;
                TypedNetworkKinds transport = CityOsmTransportWays.Kind(way);
                if (transport != TypedNetworkKinds.None) prefab = ResolveOsmTransportWay(oldWay, way, original, transport);
                else if (CityOsm.IsUtility(way))
                {
                    prefab = ResolveOsmUtility(oldWay, way, original);
                }
                else
                {
                    CityOsmEdit.CheckEditedTags(oldWay, way, OsmRoadUpgrades.EditableRoadTags);
                    prefab = ResolveOsmRoad(ref assets, oldWay, way, original, out reverse);
                    CheckOsmStreetName(oldWay, way, original, after);
                }
                if (!CityOsm.IsUtility(way) && OsmRoadGrade(way) != MapGrade.Ground)
                    AddOsmDeckElevations(way, prefab, target, elevations, ref terrain);
                changedRoadAssets.Add(way.Id, (prefab, reverse));
            }
            foreach (var pair in elevations)
            {
                float3 position = target.Positions[pair.Key];
                position.y = pair.Value;
                target.MoveNode(pair.Key, position);
            }
            foreach (var change in changes)
            {
                if (!(change.Edited is OsmWay way) || !changedRoadAssets.TryGetValue(way.Id, out var asset))
                {
                    continue;
                }
                foreach (long id in way.NodeIds)
                {
                    float3 point = target.Positions[id];
                    if (math.isfinite(point.y))
                    {
                        continue;
                    }
                    if (target.Document.Nodes[id].Tags.ContainsKey("ele"))
                    {
                        throw new FormatException($"Node {id} needs an elevation in meters.");
                    }
                    point.y = CityOsm.IsUtility(way) ? OsmUtilityHeight(asset.Prefab, point, ref terrain)
                        : TerrainUtils.SampleHeight(ref terrain, point);
                    target.MoveNode(id, point);
                }
            }

            var deckNodes = new HashSet<long>(after.Ways.Values.Where(way => CityOsm.IsLinearWay(way) && !CityOsm.IsUtility(way)
                && OsmRoadGrade(way) != MapGrade.Ground).SelectMany(way => way.NodeIds));
            var targetRoads = target.Roads.ToDictionary(way => way.Id);
            var targetBuildings = target.Buildings.ToDictionary(way => way.Id);
            List<(long Way, Entity Edge, Bezier4x2 Centerline, float HalfWidth)> frontageStreets = null;
            var affected = new HashSet<Entity>();
            foreach (CityOsmEditItem change in changes)
            {
                if (change.Edited is OsmRelation || change.Original is OsmRelation)
                {
                    var originalRelation = change.Original as OsmRelation;
                    var editedRelation = change.Edited as OsmRelation;
                    if (CityOsmAdministrativeBoundaries.IsBoundary(originalRelation) || CityOsmAdministrativeBoundaries.IsBoundary(editedRelation))
                        areas.Boundaries.Add(PlanOsmAdministrativeBoundary(change, before, after, bounds));
                    else routes.Add(PlanOsmTransit(originalRelation, editedRelation, before, after, bounds));
                    continue;
                }
                if (change.Edited is OsmNode || change.Original is OsmNode)
                {
                    if (TryPlanOsmStandalonePoint(change.Original as OsmNode, change.Edited as OsmNode, ref terrain, additionalPlacements, deletions)) continue;
                    if (!TryPlanOsmStop(change.Original, change.Edited, current, target, buildings, deletions))
                    {
                        throw new FormatException($"Node {(change.Edited ?? change.Original).Id} does not describe a supported point feature.");
                    }
                    continue;
                }
                var originalWay = (OsmWay)change.Original;
                var editedWay = (OsmWay)change.Edited;
                Entity original = OsmOriginal(originalWay);
                if (original != Entity.Null)
                {
                    affected.Add(original);
                }
                bool wasRoad = originalWay != null && CityOsm.IsLinearWay(originalWay);
                bool wasBuilding = originalWay != null && originalWay.Tags.ContainsKey("building");
                if (editedWay == null)
                {
                    if (!wasRoad && !wasBuilding)
                    {
                        throw new FormatException($"Way {originalWay.Id} has no supported city object to remove.");
                    }
                    deletions.Add(original);
                }
                else if (targetRoads.TryGetValue(editedWay.Id, out CityOsmRoad road))
                {
                    if (wasBuilding || (originalWay != null && (CityOsm.IsUtility(originalWay) != CityOsm.IsUtility(editedWay)
                        || CityOsmTransportWays.Kind(originalWay) != CityOsmTransportWays.Kind(editedWay))))
                    {
                        throw new FormatException($"Way {editedWay.Id} cannot change its kind while retaining its city identity.");
                    }
                    var asset = changedRoadAssets[editedWay.Id];
                    int count = roads.Count;
                    AddOsmRoadCourses(originalWay, editedWay, original, asset.Prefab, asset.Reverse, road, before, target, deckNodes, bounds, ref terrain, roads);
                    if (roads.Count == count) affected.Remove(original);
                }
                else if (targetBuildings.TryGetValue(editedWay.Id, out CityOsmBuilding building) && !wasRoad)
                {
                    var upgrades = CityOsmFacilityUpgrades.Additions(before, after, originalWay, editedWay);
                    if (upgrades.Count > 0)
                    {
                        foreach (string upgrade in upgrades)
                            additionalPlacements.Add(PlanOsmFacilityUpgrade(original, editedWay.Id, upgrade, bounds));
                        continue;
                    }
                    CityOsmEdit.CheckEditedTags(originalWay, editedWay, "building", "amenity", "airimayor:prefab", "name", CityOsm.FrontageTag);
                    bool exactStreet = editedWay.Tags.ContainsKey(CityOsm.FrontageTag);
                    if (original == Entity.Null || exactStreet)
                        frontageStreets ??= ReadOsmBuildingStreets(before, target, changedRoadAssets);
                    float2? entrance = building.EntranceFacing;
                    if (exactStreet && building.EntranceId is long id && originalWay != null && originalWay.NodeIds.Contains(id) &&
                        CityOsmFileEdit.SameDraftFeature(before.Nodes[id], after.Nodes[id])) entrance = null;
                    buildings.Add(ResolveOsmBuilding(originalWay, editedWay, original, building, entrance, frontageStreets, ref terrain));
                }
                else
                {
                    throw new FormatException($"Way {editedWay.Id} must describe a supported road, utility or building.");
                }
            }
            foreach (OsmBuildingPlacement placement in buildings)
            {
                if (placement.AttachParent != Entity.Null && affected.Contains(placement.AttachParent))
                {
                    throw new FormatException($"Complete the road edit and read the new curb before attaching stop {placement.WayId}.");
                }
            }
            CheckOsmMovedJunctions(current, target, affected);
            buildings.AddRange(additionalPlacements);
            CheckOsmTransitBatch(routes, buildings, deletions);
            CheckOsmAreaDependencies(areas, roads, buildings, deletions);
            bool needsConstruction = roads.Count + buildings.Count + routes.Count > 0 || areas.HasEdits;
            if (!needsConstruction && deletions.Count == 0)
                return preview ? Review(Array.Empty<(OsmBuildingPlacement, Entity)>()) : complete(before, null, null, null, default);
            BridgeResponse CheckPermissions()
            {
                if (needsConstruction && !airimayor.Setting.StaticAllowConstruction)
                    return BridgeResponse.Error(BridgeErrorKind.Conflict, "This edit requires construction permission.");
                if (deletions.Count > 0 && !airimayor.Setting.StaticAllowDemolition)
                    return BridgeResponse.Error(BridgeErrorKind.Conflict, "Removing a mapped feature requires demolition permission.");
                return null;
            }
            BridgeResponse denied = CheckPermissions();
            if (denied != null) return denied;
            BridgeResponse CheckCurrent()
            {
                return CheckPermissions() ?? checkCurrent();
            }
            var tool = World.GetOrCreateSystemManaged<BridgeToolSystem>();
            BridgeResponse Readback(IEnumerable<(OsmKind Kind, long Source, Entity Entity)> realized)
            {
                OsmDocument district = ReadOsmDocument(bounds);
                var features = district.Elements.Where(element => element.Tags.ContainsKey("airimayor:entity"))
                    .ToLookup(element => (element.Kind, CityOsm.Tag(element, "airimayor:entity")));
                var matches = new Dictionary<string, List<string>>();
                foreach (var result in realized.Distinct())
                {
                    OsmElement mapped = features[(result.Kind, OsmEntityIdentity(result.Entity))].FirstOrDefault();
                    if (mapped == null)
                    {
                        if (EntityManager.HasComponent<Edge>(result.Entity) || EntityManager.HasComponent<Node>(result.Entity)) continue;
                        return null;
                    }
                    string prefix = result.Kind.ToString().ToLowerInvariant() + "/";
                    string source = prefix + result.Source.ToString(CultureInfo.InvariantCulture);
                    if (!matches.TryGetValue(source, out var refs)) matches.Add(source, refs = new List<string>());
                    refs.Add(prefix + mapped.Id.ToString(CultureInfo.InvariantCulture));
                }
                var remaining = new HashSet<string>(features.Select(group => group.Key.Item2));
                if (!MapOsmAreaResults(areas, district, matches)) return null;
                if (deletions.Concat(routes.Where(route => route.Remove).Select(route => route.Original))
                    .Any(entity => remaining.Contains(OsmEntityIdentity(entity)))) return null;
                var realizedReferences = new
                {
                    count = matches.Count,
                    references = matches.Take(24).ToDictionary(pair => pair.Key, pair => pair.Value.Take(8).ToArray()),
                    truncated = matches.Count > 24 || matches.Values.Any(values => values.Count > 8),
                };
                return complete(district, realizedReferences, null, null, default);
            }
            BridgeResponse ReadFailure(BridgeErrorKind kind, string message)
            {
                return complete(ReadOsmDocument(bounds), null, null, message, kind);
            }
            return tool.TryQueueOsmEdit(request, bounds, roads, buildings, deletions, routes, areas, CheckCurrent, Readback, ReadFailure, preview ? Review : null)
                ? null : BridgeResponse.Error(BridgeErrorKind.Conflict, "Another city operation is in progress.");
        }

        private Entity OsmOriginal(OsmElement original)
        {
            if (original == null) return Entity.Null;
            if (!TryResolveOsmIdentity(CityOsm.Tag(original, "airimayor:entity"), out Entity entity))
                throw new FormatException($"{original.Kind} {original.Id} no longer identifies the same city object.");
            return entity;
        }

        private bool TryResolveOsmIdentity(string identity, out Entity entity)
        {
            entity = Entity.Null;
            string[] parts = identity?.Split(':');
            return parts?.Length == 2 && int.TryParse(parts[0], out int index)
                && int.TryParse(parts[1], out int version) && TryResolveExistingEntity(index, version, out entity);
        }

        private void CheckOsmMovedJunctions(CityOsmGeometry current, CityOsmGeometry target, HashSet<Entity> affected)
        {
            foreach (OsmNode node in current.Document.Nodes.Values)
            {
                if (!node.Tags.ContainsKey("airimayor:entity") || (target.Document.Nodes.TryGetValue(node.Id, out OsmNode edited)
                    && CityOsmEdit.SameNodePosition(node, edited)))
                {
                    continue;
                }
                Entity entity = OsmOriginal(node);
                if (!EntityManager.HasBuffer<ConnectedEdge>(entity))
                {
                    continue;
                }
                foreach (ConnectedEdge connection in EntityManager.GetBuffer<ConnectedEdge>(entity, true))
                {
                    if (!affected.Contains(connection.m_Edge))
                    {
                        throw new FormatException($"Junction {node.Id} also serves an unedited connection. Include every connected road before moving it.");
                    }
                }
            }
        }

        private void CheckOsmStreetName(OsmWay original, OsmWay edited, Entity edge, OsmDocument after)
        {
            if (edge == Entity.Null || OsmRequestedName(original, edited) == null || !EntityManager.HasComponent<Aggregated>(edge))
            {
                return;
            }
            Entity aggregate = EntityManager.GetComponentData<Aggregated>(edge).m_Aggregate;
            if (!EntityManager.HasBuffer<AggregateElement>(aggregate))
            {
                throw new FormatException($"Read the entire named street before renaming way {edited.Id}.");
            }
            string target = CityOsm.Tag(edited, "name");
            foreach (AggregateElement part in EntityManager.GetBuffer<AggregateElement>(aggregate, true))
            {
                if (!after.Ways.TryGetValue(1L + part.m_Edge.Index, out OsmWay way)
                    || CityOsm.Tag(way, "airimayor:entity") != OsmEntityIdentity(part.m_Edge)
                    || CityOsm.Tag(way, "name") != target)
                {
                    throw new FormatException($"Name all parts of the existing street together when renaming way {edited.Id}.");
                }
            }
        }

        private static string OsmRequestedName(OsmElement original, OsmElement edited)
        {
            string name = CityOsm.Tag(edited, "name");
            return name == CityOsm.Tag(original, "name") ? null : name ?? string.Empty;
        }

        private static MapGrade OsmRoadGrade(OsmWay way)
        {
            string layer = CityOsm.Tag(way, "layer");
            string bridge = CityOsm.Tag(way, "bridge");
            string tunnel = CityOsm.Tag(way, "tunnel");
            bool raised = bridge != null && bridge != "no";
            bool buried = tunnel != null && tunnel != "no";
            if ((raised && buried) || (layer != null && (!int.TryParse(layer, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int rank) || math.sign(rank) != (raised ? 1 : buried ? -1 : 0))))
            {
                throw new FormatException($"Way {way.Id} needs compatible bridge, tunnel and relative layer tags.");
            }
            return raised ? MapGrade.Bridge : buried ? MapGrade.Tunnel : MapGrade.Ground;
        }

        private void AddOsmDeckElevations(OsmWay way, Entity prefab, CityOsmGeometry city,
            Dictionary<long, float> elevations, ref TerrainHeightData terrain)
        {
            var geometry = EntityManager.GetComponentData<NetGeometryData>(prefab);
            var placeable = EntityManager.GetComponentData<PlaceableNetData>(prefab);
            float step = World.GetOrCreateSystemManaged<NetToolSystem>().elevationStep;

            int layer = CityOsm.Tag(way, "layer") is string raw
                ? int.Parse(raw, CultureInfo.InvariantCulture) : OsmRoadGrade(way) == MapGrade.Tunnel ? -1 : 1;
            TerrainHeightData site = terrain;
            CityOsmEdit.SupplyDeckHeights(way, city, elevations, layer, geometry.m_ElevationLimit, step,
                new float2(placeable.m_ElevationRange.min, placeable.m_ElevationRange.max),
                point => TerrainUtils.SampleHeight(ref site, point));
        }

        private void AddOsmRoadCourses(OsmWay originalWay, OsmWay way, Entity original, Entity prefab,
            bool reverse, CityOsmRoad road, OsmDocument before, CityOsmGeometry target, HashSet<long> raisedNodes, float4 bounds,
            ref TerrainHeightData terrain, List<OsmRoadPlacement> placements)
        {
            bool isUtility = CityOsm.IsUtility(way);
            bool roadUpgrades = !isUtility && CityOsmTransportWays.Kind(way) == TypedNetworkKinds.None;
            Entity source = original;
            bool invertedWay = originalWay != null && (way.NodeIds[0] == originalWay.NodeIds.Last()
                || way.NodeIds.Last() == originalWay.NodeIds[0]);
            bool invertNative = invertedWay != reverse;
            CompositionFlags existing = source != Entity.Null && EntityManager.HasComponent<Upgraded>(source)
                ? EntityManager.GetComponentData<Upgraded>(source).m_Flags : default;
            CompositionFlags previous = invertNative ? NetCompositionHelpers.InvertCompositionFlags(existing) : existing;
            CompositionFlags requested = previous;
            MapGrade? grade = isUtility ? (MapGrade?)null : OsmRoadGrade(way);
            if (roadUpgrades)
            {
                Entity composition = source == Entity.Null || EntityManager.GetComponentData<PrefabRef>(source).m_Prefab != prefab
                    || !EntityManager.HasComponent<Composition>(source)
                    ? Entity.Null : EntityManager.GetComponentData<Composition>(source).m_Edge;
                OsmRoadFeatures? actual = ReadRoadGrade(EntityManager, composition) == grade
                    ? OsmRoadComposition.Read(EntityManager, composition) : null;
                if (invertNative && actual.HasValue) actual = actual.Value.Reversed();
                requested = OsmRoadUpgrades.Resolve(way, previous, reverse, flags =>
                    flags == previous && actual.HasValue ? actual.Value
                        : OsmRoadComposition.ReadPrefab(m_System, prefab, flags, grade.Value,
                            World.GetOrCreateSystemManaged<CityConfigurationSystem>().leftHandTraffic));
                if (source != Entity.Null && requested == previous && !invertedWay && !reverse
                    && OsmRoadUpgrades.OnlyFeatureTagsChanged(originalWay, way) && originalWay.NodeIds.SequenceEqual(way.NodeIds)
                    && road.Sections.Count == 1 && way.NodeIds.All(id => CityOsmEdit.SameNodePosition(before.Nodes[id], target.Document.Nodes[id])))
                    return;
            }
            CompositionFlags added = requested & ~previous;
            if (roadUpgrades && added != default) CheckOsmRoadUpgrades(way.Id, prefab, added);
            bool explicitHeights = way.NodeIds.Any(id =>
            {
                OsmNode node = target.Document.Nodes[id];
                return node.Tags.ContainsKey("ele") && (originalWay != null || !before.Nodes.TryGetValue(id, out OsmNode originalNode)
                    || CityOsm.Position(originalNode).y != CityOsm.Position(node).y);
            });
            int start = 0;
            foreach (CityOsmSection section in road.Sections)
            {
                int end = way.NodeIds.IndexOf(section.EndNode, start + 1);
                foreach (var piece in CityOsmEdit.Courses(way.NodeIds, start, end, section))
                {
                    long startId = reverse ? piece.End : piece.Start;
                    long endId = reverse ? piece.Start : piece.End;
                    RoadPath curve = reverse ? new RoadPath(piece.Curve.D, piece.Curve.C, piece.Curve.B, piece.Curve.A) : piece.Curve;
                    if (startId == endId || !math.all(math.isfinite(curve.A)) || !math.all(math.isfinite(curve.D))
                        || math.distancesq(curve.A.xz, curve.D.xz) < 0.01f)
                    {
                        throw new FormatException($"Way {way.Id} needs distinct connected points and a finite course.");
                    }
                    bool approach = grade == MapGrade.Ground
                        && (raisedNodes.Contains(startId) || raisedNodes.Contains(endId))
                        && !way.Tags.ContainsKey("bridge") && !way.Tags.ContainsKey("tunnel") && !way.Tags.ContainsKey("layer");
                    bool ground = grade == MapGrade.Ground && !approach && !explicitHeights;
                    if (ground)
                    {
                        var native = new Curve { m_Bezier = new Bezier4x3(curve.A, curve.B, curve.C, curve.D) };
                        var fitted = NetUtils.AdjustPosition(native, true, false, true, ref terrain).m_Bezier;
                        curve = new RoadPath(fitted.a, fitted.b, fitted.c, fitted.d);
                    }
                    CityOsmEdit.RequireCourseInside(way.Id, curve, bounds);
                    placements.Add(new OsmRoadPlacement
                    {
                        WayId = way.Id, StartId = startId, EndId = endId, Curve = curve, Original = original,
                        UpgradeSource = source, InvertUpgrades = invertNative, Upgrades = requested,
                        WriteUpgrades = roadUpgrades && (original == Entity.Null || requested != previous),
                        StartPosition = target.Positions[startId], EndPosition = target.Positions[endId],
                        Prefab = prefab, Start = OsmEndpoint(target.Document.Nodes[startId]), End = OsmEndpoint(target.Document.Nodes[endId]),
                        Ground = ground, Grade = approach ? null : grade, Name = OsmRequestedName(originalWay, way),
                    });
                    original = Entity.Null;
                }
                start = end;
            }
        }

        private Entity OsmEndpoint(OsmNode node) => node.Tags.ContainsKey("airimayor:entity") ? OsmOriginal(node) : Entity.Null;

        private void CheckOsmRoadUpgrades(long way, Entity prefab, CompositionFlags added)
        {
            var road = EntityManager.GetComponentData<NetData>(prefab);
            if ((added.m_General & ~road.m_GeneralFlagMask) != 0 ||
                ((added.m_Left | added.m_Right) & ~road.m_SideFlagMask) != 0)
                throw new FormatException($"The road asset for way {way} does not support the requested upgrades.");
            CompositionFlags available = default;
            using (var assets = NetPrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity asset in assets)
                {
                    if (!EntityManager.HasComponent<PlaceableNetData>(asset) || IsLocked(asset)) continue;
                    var upgrade = EntityManager.GetComponentData<PlaceableNetData>(asset);
                    if ((upgrade.m_PlacementFlags & (PlacementFlags.IsUpgrade | PlacementFlags.UpgradeOnly)) == 0) continue;
                    available |= upgrade.m_SetUpgradeFlags;
                }
            }
            CompositionFlags.Side sides = available.m_Left | available.m_Right;
            if ((added.m_General & ~available.m_General) != 0 || ((added.m_Left | added.m_Right) & ~sides) != 0)
                throw new FormatException($"The city has no unlocked upgrade for the requested features on way {way}.");
        }
    }
}
