using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    internal static class OsmRoadComposition
    {
        internal static OsmRoadFeatures? Read(EntityManager manager, Entity composition)
        {
            if (!manager.HasComponent<NetCompositionData>(composition) || !manager.HasBuffer<NetCompositionLane>(composition))
                return null;

            var measurement = new Measurement();
            foreach (NetCompositionLane lane in manager.GetBuffer<NetCompositionLane>(composition, true))
                measurement.AddLane(manager, lane);
            if (manager.HasBuffer<NetCompositionObject>(composition))
            {
                foreach (NetCompositionObject item in manager.GetBuffer<NetCompositionObject>(composition, true))
                {
                    measurement.AddObject(manager, item.m_Prefab, item.m_Position.x,
                        item.m_Spacing, (item.m_Flags & SubObjectFlags.OnMedian) != 0);
                }
            }
            return measurement.Features(manager.GetComponentData<NetCompositionData>(composition).m_Flags);
        }

        internal static OsmRoadFeatures ReadPrefab(SystemBase system, Entity prefab, CompositionFlags flags,
            MapGrade grade, bool leftHandTraffic)
        {
            EntityManager manager = system.EntityManager;
            var geometry = manager.GetComponentData<NetGeometryData>(prefab);
            flags.m_General |= CompositionFlags.General.Edge;
            if (grade == MapGrade.Bridge) flags.m_General |= CompositionFlags.General.Elevated;
            if (grade == MapGrade.Tunnel) flags.m_General |= CompositionFlags.General.Tunnel;
            if (((geometry.m_Flags & GeometryFlags.IsLefthanded) != 0) != leftHandTraffic)
            {
                if ((geometry.m_Flags & GeometryFlags.InvertCompositionHandedness) != 0)
                    flags.m_General |= CompositionFlags.General.Invert;
                if ((geometry.m_Flags & GeometryFlags.FlipCompositionHandedness) != 0)
                    flags.m_General |= CompositionFlags.General.Flip;
            }
            var composed = flags;
            if (manager.HasBuffer<NetGeometryEdgeState>(prefab))
            {
                foreach (NetGeometryEdgeState state in manager.GetBuffer<NetGeometryEdgeState>(prefab, true))
                    if (NetCompositionHelpers.TestEdgeFlags(state, flags)) composed |= state.m_State;
            }

            using var pieces = new NativeList<NetCompositionPiece>(32, Allocator.Temp);
            using var lanes = new NativeList<NetCompositionLane>(32, Allocator.Temp);
            var data = new NetCompositionData { m_Flags = composed };
            NetCompositionHelpers.GetCompositionPieces(pieces, manager.GetBuffer<NetGeometrySection>(prefab, true).AsNativeArray(),
                composed, system.GetBufferLookup<NetSubSection>(true), system.GetBufferLookup<NetSectionPiece>(true));
            NetCompositionHelpers.CalculateCompositionData(ref data, pieces.AsArray(), system.GetComponentLookup<NetPieceData>(true),
                system.GetComponentLookup<NetVertexMatchData>(true));
            NetCompositionHelpers.AddCompositionLanes(Entity.Null, ref data, pieces, lanes, default,
                system.GetComponentLookup<NetLaneData>(true), system.GetBufferLookup<NetPieceLane>(true));

            var measurement = new Measurement();
            foreach (NetCompositionLane lane in lanes) measurement.AddLane(manager, lane);
            foreach (NetCompositionPiece piece in pieces)
            {
                if (!manager.HasBuffer<NetPieceObject>(piece.m_Piece)) continue;
                bool inverted = (piece.m_SectionFlags & NetSectionFlags.Invert) != 0;
                CompositionFlags pieceFlags = inverted ? NetCompositionHelpers.InvertCompositionFlags(composed) : composed;
                NetSectionFlags section = inverted ? NetCompositionHelpers.InvertSectionFlags(piece.m_SectionFlags) : piece.m_SectionFlags;
                foreach (NetPieceObject item in manager.GetBuffer<NetPieceObject>(piece.m_Piece, true))
                {
                    if (!NetCompositionHelpers.TestObjectFlags(item, pieceFlags, section)) continue;
                    float offset = piece.m_Offset.x + (inverted ? -item.m_Position.x : item.m_Position.x);
                    measurement.AddObject(manager, item.m_Prefab, offset,
                        item.m_Spacing.z, (section & NetSectionFlags.Median) != 0);
                }
            }
            return measurement.Features(composed);
        }

        private struct Measurement
        {
            private bool m_Lit;
            private SideMeasurement m_Left, m_Right;

            internal void AddLane(EntityManager manager, NetCompositionLane lane)
            {
                if ((lane.m_Flags & (LaneFlags.Virtual | LaneFlags.Master)) != 0 || math.abs(lane.m_Position.x) <= 0.01f)
                    return;
                ref SideMeasurement side = ref (lane.m_Position.x < 0 ? ref m_Left : ref m_Right);
                if ((lane.m_Flags & LaneFlags.Parking) != 0 && manager.HasComponent<ParkingLaneData>(lane.m_Lane)
                    && (manager.GetComponentData<ParkingLaneData>(lane.m_Lane).m_RoadTypes & RoadTypes.Car) != 0)
                    side.Parking = true;
                if ((lane.m_Flags & LaneFlags.Pedestrian) != 0)
                {
                    side.Sidewalk = true;
                    side.Width = math.max(side.Width, manager.GetComponentData<NetLaneData>(lane.m_Lane).m_Width);
                }
            }

            internal void AddObject(EntityManager manager, Entity prefab, float offset, float spacing, bool median)
            {
                if (manager.HasComponent<StreetLightData>(prefab)) m_Lit = true;
                if (median || spacing <= 0.1f || !manager.HasComponent<TreeData>(prefab)) return;
                if (offset < -0.01f) m_Left.Trees = true;
                if (offset > 0.01f) m_Right.Trees = true;
            }

            internal OsmRoadFeatures Features(CompositionFlags flags) =>
                new OsmRoadFeatures(m_Lit, m_Left.Features(flags.m_Left), m_Right.Features(flags.m_Right));
        }

        private struct SideMeasurement
        {
            internal bool Parking, Trees, Sidewalk;
            internal float Width;

            internal OsmRoadSideFeatures Features(CompositionFlags.Side flags) => new OsmRoadSideFeatures(
                Parking, Trees || (flags & CompositionFlags.Side.SecondaryBeautification) != 0,
                (flags & CompositionFlags.Side.PrimaryBeautification) != 0, Sidewalk,
                Width > 0f && math.isfinite(Width) ? Width : (float?)null);
        }
    }
}
