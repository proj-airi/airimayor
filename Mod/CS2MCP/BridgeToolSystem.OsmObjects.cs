using System;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using AgeMask = Game.Tools.AgeMask;

namespace CS2MCP
{
    public sealed partial class BridgeToolSystem
    {
        private void CreateOsmObject(OsmBuildingPlacement item)
        {
            var controlPoints = new NativeList<ControlPoint>(1, Allocator.TempJob);
            NativeReference<AttachmentData> attachmentPrefab = default;
            try
            {
                controlPoints.Add(new ControlPoint
                {
                    m_Position = item.Position,
                    m_HitPosition = item.Position,
                    m_Rotation = item.Rotation,
                    m_OriginalEntity = item.AttachParent,
                });
                AttachmentData attachment = SelectOsmBuildingAttachment(item);
                if (attachment.m_Entity != Entity.Null)
                    attachmentPrefab = new NativeReference<AttachmentData>(attachment, Allocator.TempJob);
                JobHandle handle = base.CreateDefinitions(
                    item.Prefab,
                    Entity.Null,
                    Entity.Null,
                    item.UpgradeOwner,
                    item.Original,
                    Entity.Null,
                    m_CityConfigurationSystem.defaultTheme,
                    controlPoints,
                    attachmentPrefab,
                    false,
                    m_CityConfigurationSystem.leftHandTraffic,
                    false,
                    false,
                    0f,
                    0f,
                    0f,
                    0f,
                    0f,
                    RandomSeed.Next(),
                    Snap.None,
                    AgeMask.Mature,
                    randomizeAge: false,
                    age: ToolUtils.GetAge(AgeMask.Mature),
                    decorationMode: false,
                    overrides: default,
                    inputDeps: default);
                handle.Complete();
            }
            finally
            {
                if (attachmentPrefab.IsCreated) attachmentPrefab.Dispose();
                controlPoints.Dispose();
            }
        }

        private AttachmentData SelectOsmBuildingAttachment(OsmBuildingPlacement item)
        {
            if (item.Original != Entity.Null || item.UpgradeOwner != Entity.Null
                || !EntityManager.HasComponent<PlaceholderBuildingData>(item.Prefab)) return default;

            var placeholder = EntityManager.GetComponentData<PlaceholderBuildingData>(item.Prefab);
            var zone = EntityManager.GetComponentData<ZoneData>(placeholder.m_ZonePrefab);
            var parent = EntityManager.GetComponentData<BuildingData>(item.Prefab);
            var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            var candidates = GetEntityQuery(ComponentType.ReadOnly<BuildingData>(), ComponentType.ReadOnly<SpawnableBuildingData>(),
                ComponentType.ReadOnly<BuildingSpawnGroupData>(), ComponentType.ReadOnly<PrefabData>());
            AttachmentData attachment = default;
            float bestScore = 0f;
            string bestName = null;
            candidates.SetSharedComponentFilter(new BuildingSpawnGroupData(zone.m_ZoneType));
            try
            {
                using (NativeArray<Entity> assets = candidates.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity asset in assets)
                    {
                        if (EntityManager.GetComponentData<SpawnableBuildingData>(asset).m_Level != 1) continue;
                        var property = EntityManager.GetComponentData<BuildingData>(asset);
                        if (math.any(property.m_LotSize > parent.m_LotSize)) continue;
                        float score = OsmAttachmentScore(parent, property);
                        if (score <= 0f || score < bestScore) continue;
                        string name = prefabs.GetPrefab<PrefabBase>(asset).name;
                        if (score == bestScore && string.CompareOrdinal(name, bestName) >= 0) continue;
                        bestScore = score;
                        bestName = name;
                        attachment = new AttachmentData
                        {
                            m_Entity = asset,
                            m_Offset = new float3(0f, 0f, (parent.m_LotSize.y - property.m_LotSize.y) * 4f),
                        };
                    }
                }
            }
            finally
            {
                candidates.ResetFilter();
            }
            if (attachment.m_Entity == Entity.Null)
                throw new InvalidOperationException($"The game has no rentable building that fits facility {item.WayId}.");
            return attachment;
        }

        private static float OsmAttachmentScore(BuildingData parent, BuildingData property)
        {
            int2 lot = parent.m_LotSize;
            int2 size = property.m_LotSize;
            int2 gap = math.select(lot - size, 0, size == lot - 1);
            var access = new bool2((parent.m_Flags & BuildingFlags.LeftAccess) != 0, (parent.m_Flags & BuildingFlags.RightAccess) != 0);
            var propertyAccess = new bool2((property.m_Flags & BuildingFlags.LeftAccess) != 0, (property.m_Flags & BuildingFlags.RightAccess) != 0);
            float score = size.x * size.y * 1.025f + gap.x * size.y * 0.975f + lot.x * gap.y * 0.575f;
            return score / (lot.x * lot.y) * math.csum(math.select(0.01f, 0.5f, access == propertyAccess));
        }
    }
}
