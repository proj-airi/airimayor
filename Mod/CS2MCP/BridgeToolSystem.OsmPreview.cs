using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using InstalledUpgrade = Game.Buildings.InstalledUpgrade;
using Transform = Game.Objects.Transform;

namespace CS2MCP
{
    public sealed partial class BridgeToolSystem
    {
        private struct OsmRoadWitness
        {
            public long WayId;
            public Entity Entity, Preview;
            public string Name;
        }

        private void CaptureOsmPreview()
        {
            var used = new HashSet<Entity>();

            using (NativeArray<Entity> edges = m_OsmTempEdges.ToEntityArray(Allocator.Temp))
            using (NativeArray<Entity> objects = m_OsmTempObjects.ToEntityArray(Allocator.Temp))
            {
                var edgeStarts = edges.ToLookup(entity => PreviewLocation(entity, EntityManager.GetComponentData<Curve>(entity).m_Bezier.a));
                var objectPositions = objects.ToLookup(entity => PreviewLocation(entity, EntityManager.GetComponentData<Transform>(entity).m_Position));
                var objectsByPrefab = objects.ToLookup(entity => EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab);
                foreach (OsmRoadPlacement road in m_OsmEdit.Roads)
                    CaptureOsmCourse(road, edgeStarts, used);
                foreach (OsmBuildingPlacement obj in m_OsmEdit.Buildings)
                {
                    Entity found = Entity.Null;
                    var candidates = obj.CurbRequest.HasValue
                        ? objectsByPrefab[obj.Prefab] : NearbyPreviews(objectPositions, obj.Prefab, obj.Position);
                    foreach (Entity candidate in candidates)
                    {
                        Temp temp = EntityManager.GetComponentData<Temp>(candidate);
                        if (temp.m_Original != obj.Original || (temp.m_Flags & (TempFlags.Cancel | TempFlags.Delete)) != 0 ||
                            used.Contains(candidate) || !MatchesOsmObject(obj, candidate, preview: true)) continue;
                        if (found != Entity.Null) throw new InvalidOperationException("Ambiguous object preview for OSM feature " + obj.WayId + ".");
                        found = candidate;
                    }
                    if (found == Entity.Null) throw new InvalidOperationException("Missing placement or attachment for OSM feature " + obj.WayId + ".");
                    CheckOsmBuildingFrontage(obj, found);
                    used.Add(found);
                    OsmBuildingPlacement accepted = obj;
                    if (obj.CurbRequest.HasValue)
                    {
                        Transform pose = EntityManager.GetComponentData<Transform>(found);
                        CityOsmEdit.RequireInside(obj.WayId, pose.m_Position, m_OsmEdit.Bounds);
                        accepted.Position = pose.m_Position;
                        accepted.Rotation = pose.m_Rotation;
                    }
                    m_OsmEdit.Objects.Add((accepted, obj.Original == Entity.Null ? found : obj.Original));
                }
            }
        }

        private (Entity, int2) PreviewLocation(Entity entity, float3 position) =>
            (EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab, (int2)math.floor(position.xz));

        private static IEnumerable<Entity> NearbyPreviews(ILookup<(Entity, int2), Entity> locations, Entity prefab, float3 position)
        {
            int2 cell = (int2)math.floor(position.xz);
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    foreach (Entity entity in locations[(prefab, cell + new int2(x, y))])
                        yield return entity;
        }

        private void CaptureOsmCourse(OsmRoadPlacement road, ILookup<(Entity, int2), Entity> edgeStarts,
            HashSet<Entity> used)
        {
            Bezier4x3 expected = road.Bezier;
            var course = new List<Entity>();
            float progress = 0f;
            Entity nextNode = Entity.Null;
            bool foundOriginal = road.Original == Entity.Null;
            while (progress < 1f)
            {
                Entity found = Entity.Null;
                float end = progress;
                foreach (Entity candidate in NearbyPreviews(edgeStarts, road.Prefab, MathUtils.Position(expected, progress)))
                {
                    if (used.Contains(candidate) || course.Contains(candidate)) continue;
                    Temp temp = EntityManager.GetComponentData<Temp>(candidate);
                    if ((temp.m_Flags & (TempFlags.Delete | TempFlags.Cancel)) != 0 ||
                        (temp.m_Original != Entity.Null && temp.m_Original != road.Original)) continue;
                    Edge edge = EntityManager.GetComponentData<Edge>(candidate);
                    if (nextNode != Entity.Null && edge.m_Start != nextNode) continue;
                    Bezier4x3 curve = EntityManager.GetComponentData<Curve>(candidate).m_Bezier;
                    if (!MatchesCourseSpan(expected, curve, progress, matchHeight: !road.Ground, out float next)) continue;
                    if (found != Entity.Null) return;
                    found = candidate;
                    end = next;
                }
                if (found == Entity.Null) return;
                course.Add(found);
                foundOriginal |= EntityManager.GetComponentData<Temp>(found).m_Original == road.Original;
                nextNode = EntityManager.GetComponentData<Edge>(found).m_End;
                progress = end;
            }
            if (!foundOriginal) return;
            Entity start = EntityManager.GetComponentData<Edge>(course[0]).m_Start;
            m_OsmEdit.Junctions.Add((road.StartId, OsmAppliedIdentity(start)));
            m_OsmEdit.Junctions.Add((road.EndId, OsmAppliedIdentity(nextNode)));
            foreach (Entity found in course)
            {
                used.Add(found);
                m_OsmEdit.Edges.Add(new OsmRoadWitness
                {
                    WayId = road.WayId, Entity = OsmAppliedIdentity(found), Preview = found, Name = road.Name,
                });
            }
        }

        private static bool MatchesCourseSpan(Bezier4x3 expected, Bezier4x3 actual, float start, bool matchHeight, out float end)
        {
            end = start;
            float3 startPosition = MathUtils.Position(expected, start);
            if (math.distance(actual.a.xz, startPosition.xz) > 0.5f || (matchHeight && math.abs(actual.a.y - startPosition.y) > 1f))
                return false;
            for (int i = 1; i <= 4; i++)
            {
                float3 point = MathUtils.Position(actual, i * 0.25f);
                float distance = MathUtils.Distance(expected.xz, point.xz, out float t);
                if (i == 4 && math.distance(point.xz, expected.d.xz) <= 0.5f) t = 1f;
                if (distance > 0.5f || t <= end || (matchHeight && math.abs(point.y - MathUtils.Position(expected, t).y) > 1f))
                    return false;
                end = t;
            }
            return true;
        }

        private Entity OsmAppliedIdentity(Entity entity)
        {
            if (!EntityManager.HasComponent<Temp>(entity)) return entity;
            Temp temp = EntityManager.GetComponentData<Temp>(entity);
            return temp.m_Original != Entity.Null && (temp.m_Flags & (TempFlags.Replace | TempFlags.Combine)) == 0
                ? temp.m_Original : entity;
        }

        private bool MatchesOsmObject(OsmBuildingPlacement obj, Entity entity, bool preview = false)
        {
            if (EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab != obj.Prefab) return false;
            if (obj.UpgradeOwner != Entity.Null)
                return MatchesOsmFacilityUpgrade(obj, entity);
            if (obj.AttachParent != Entity.Null && (!EntityManager.HasComponent<Game.Objects.Attached>(entity) ||
                OsmAppliedIdentity(EntityManager.GetComponentData<Game.Objects.Attached>(entity).m_Parent) != obj.AttachParent))
                return false;

            Transform transform = EntityManager.GetComponentData<Transform>(entity);
            if (preview && obj.CurbRequest is float3 requested)
                return CityOsmInfrastructure.MatchesCurbSnap(requested, obj.Position, obj.Rotation, transform.m_Position, transform.m_Rotation);

            return math.distance(obj.Position.xz, transform.m_Position.xz) <= 0.5f &&
                (!math.isfinite(obj.Position.y) || math.abs(obj.Position.y - transform.m_Position.y) <= 1f) &&
                math.abs(math.dot(obj.Rotation.value, transform.m_Rotation.value)) >= 0.9999f;
        }

        private void CheckOsmBuildingFrontage(OsmBuildingPlacement placement, Entity entity)
        {
            if (placement.FrontageWay is not long way) return;
            Entity access = EntityManager.GetComponentData<Game.Buildings.Building>(entity).m_RoadEdge;
            Entity edge = OsmAppliedIdentity(access);
            if (edge != Entity.Null && (edge == placement.FrontageEdge || m_OsmEdit.Edges.Any(road =>
                road.WayId == way && (road.Entity == edge || road.Preview == access)))) return;
            throw new InvalidOperationException($"Building {placement.WayId} does not connect to street way {way}.");
        }

        private bool MatchesOsmFacilityUpgrade(OsmBuildingPlacement placement, Entity entity)
        {
            if (!EntityManager.HasComponent<Owner>(entity) ||
                OsmAppliedIdentity(EntityManager.GetComponentData<Owner>(entity).m_Owner) != placement.UpgradeOwner)
                return false;
            Transform pose = EntityManager.GetComponentData<Transform>(entity);
            if (math.distance(placement.Position.xz, pose.m_Position.xz) > 0.5f) return false;
            CityOsmEdit.RequireInside(placement.WayId, pose.m_Position, m_OsmEdit.Bounds);
            if (EntityManager.HasComponent<BuildingData>(placement.Prefab))
            {
                var building = EntityManager.GetComponentData<BuildingData>(placement.Prefab);
                float2 lot = (float2)building.m_LotSize * Game.Zones.ZoneUtils.CELL_SIZE;
                foreach (float3 corner in CityOsm.Corners(pose.m_Position, pose.m_Rotation, lot))
                    CityOsmEdit.RequireInside(placement.WayId, corner, m_OsmEdit.Bounds);
            }
            return true;
        }

        private void VerifyAppliedOsmEdit()
        {
            foreach (Entity target in m_OsmEdit.Deletions)
                if (EntityManager.Exists(target) && !EntityManager.HasComponent<Deleted>(target))
                    throw new InvalidOperationException("A requested removal could not be confirmed.");
            foreach (var obj in m_OsmEdit.Objects)
            {
                if (!IsAppliedOsmFeature(obj.Entity) || !MatchesOsmObject(obj.Placement, obj.Entity))
                    throw new InvalidOperationException("Placement could not be confirmed for OSM feature " + obj.Placement.WayId + ".");
                CheckOsmBuildingFrontage(obj.Placement, obj.Entity);
            }
        }

        private bool IsAppliedOsmFeature(Entity entity) => EntityManager.Exists(entity) &&
            !EntityManager.HasComponent<Deleted>(entity) && !EntityManager.HasComponent<Temp>(entity) &&
            EntityManager.HasComponent<PrefabRef>(entity);

        private bool AppliedOsmFacilityUpgradesMatch()
        {
            foreach (var (placement, entity) in m_OsmEdit.Objects)
            {
                if (placement.UpgradeOwner == Entity.Null) continue;
                var installed = EntityManager.GetBuffer<InstalledUpgrade>(placement.UpgradeOwner, true);
                bool found = false;
                foreach (InstalledUpgrade upgrade in installed)
                    if (upgrade.m_Upgrade == entity) found = true;
                if (!found) return false;
            }
            return true;
        }

        private IEnumerable<(OsmKind, long, Entity)> AppliedOsmEntities()
        {
            foreach (var (id, entity) in m_OsmEdit.Junctions)
                if (IsAppliedOsmFeature(entity)) yield return (OsmKind.Node, id, entity);
            foreach (OsmRoadWitness road in m_OsmEdit.Edges)
                if (IsAppliedOsmFeature(road.Entity)) yield return (OsmKind.Way, road.WayId, road.Entity);
            foreach (var obj in m_OsmEdit.Objects)
            {
                Entity owner = obj.Placement.UpgradeOwner;
                yield return (obj.Placement.Kind, obj.Placement.WayId,
                    owner == Entity.Null ? obj.Entity : owner);
            }
            foreach (var boundary in m_OsmEdit.Areas.Boundaries)
                if (!boundary.Remove) yield return (OsmKind.Relation, boundary.RelationId, boundary.Realized);
            foreach (var route in m_OsmEdit.Routes)
                if (!route.Remove) yield return (OsmKind.Relation, route.RelationId, route.Realized);
        }

        private bool ApplyOsmNames()
        {
            var service = World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
            if (m_OsmEdit.SubmittedNames != null)
            {
                foreach (var pair in m_OsmEdit.SubmittedNames)
                {
                    bool exists = service.TryGetCustomName(pair.Key, out string actual);
                    if (pair.Value.Length == 0 ? exists : !exists || actual != pair.Value)
                        throw new InvalidOperationException("The city name change could not be confirmed.");
                    if (EntityManager.HasComponent<Game.UI.CustomName>(pair.Key) != exists)
                        throw new InvalidOperationException("The city did not retain its name change.");
                }
                return true;
            }
            var names = new Dictionary<Entity, string>();
            var namedEdges = new Dictionary<Entity, string>();
            var streets = new HashSet<Entity>();
            foreach (var item in m_OsmEdit.Objects)
            {
                if (item.Placement.Name != null) names.Add(item.Entity, item.Placement.Name);
            }
            foreach (var boundary in m_OsmEdit.Areas.Boundaries)
                if (!boundary.Remove && boundary.Name != null) names.Add(boundary.Realized, boundary.Name);
            foreach (var route in m_OsmEdit.Routes)
                if (!route.Remove && route.Name != null) names.Add(route.Realized, route.Name);
            foreach (OsmRoadWitness item in m_OsmEdit.Edges)
            {
                if (item.Name == null || !IsAppliedOsmFeature(item.Entity)) continue;
                Entity edge = item.Entity;
                namedEdges[edge] = item.Name;
                Entity street = EntityManager.HasComponent<Aggregated>(edge)
                    ? EntityManager.GetComponentData<Aggregated>(edge).m_Aggregate : Entity.Null;
                if (!EntityManager.HasBuffer<AggregateElement>(street)) return false;
                streets.Add(street);
            }
            foreach (Entity street in streets)
            {
                DynamicBuffer<AggregateElement> members = EntityManager.GetBuffer<AggregateElement>(street, true);
                if (members.Length == 0) return false;
                if (!namedEdges.TryGetValue(members[0].m_Edge, out string requestedName)) continue;
                if (requestedName.Length > 0 && service.GetRenderedLabelName(street) == requestedName) continue;
                bool complete = true;
                foreach (AggregateElement member in members)
                {
                    if (!namedEdges.TryGetValue(member.m_Edge, out string intended) || intended != requestedName)
                    {
                        complete = false;
                        break;
                    }
                }
                if (complete) names.Add(street, requestedName);
            }
            if (names.Count == 0) return true;
            foreach (var pair in names) service.SetCustomName(pair.Key, pair.Value);
            m_OsmEdit.SubmittedNames = names;
            return false;
        }
    }
}
