using System;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    internal static class CityOsmInfrastructure
    {
        internal const float CurbSnapMeters = 8f;

        internal static (float3 Position, quaternion Rotation)? SnapCurbArea(float3 requested, Segment segment,
            NetCompositionData road, NetCompositionArea area, float radius)
        {
            if ((area.m_Flags & NetAreaFlags.Buildable) == 0 || radius >= area.m_Width * 0.51f)
                return null;

            Bezier4x3 curb = MathUtils.Lerp(segment.m_Left, segment.m_Right, 0.5f + area.m_Position.x / road.m_Width);
            MathUtils.Distance(curb.xz, requested.xz, out float t);
            float3 position = MathUtils.Position(curb, t);
            float2 snap = MathUtils.Position(MathUtils.Lerp(segment.m_Left, segment.m_Right,
                0.5f + area.m_SnapPosition.x / road.m_Width), t).xz;
            float margin = math.max(0f, math.min(area.m_Width * 0.5f,
                math.abs(area.m_SnapPosition.x - area.m_Position.x) + area.m_SnapWidth * 0.5f) - radius);
            position.xz += MathUtils.ClampLength(snap - position.xz, margin);
            position.xz += MathUtils.ClampLength(requested.xz - position.xz, math.max(0f, area.m_SnapWidth * 0.5f - radius));
            position.y += area.m_Position.y;

            float2 forward = MathUtils.Left(math.normalizesafe(MathUtils.Tangent(curb, t).xz));
            if ((area.m_Flags & NetAreaFlags.Median) != 0)
            {
                var raised = (road.m_Flags.m_Left ^ road.m_Flags.m_Right) & CompositionFlags.Side.Raised;
                float2 center = MathUtils.Position(MathUtils.Lerp(segment.m_Left, segment.m_Right, 0.5f), t).xz;
                bool invert = raised != 0 ? (road.m_Flags.m_Left & CompositionFlags.Side.Raised) != 0
                    : math.dot(center - requested.xz, forward) < 0f;
                if (invert) forward = -forward;
            }
            else if ((area.m_Flags & NetAreaFlags.Invert) != 0)
            {
                forward = -forward;
            }
            return (position, quaternion.RotateY(math.atan2(forward.x, forward.y)));
        }

        internal static float CurbDistance(float3 requested, float3 actual) =>
            math.isfinite(requested.y) ? math.distance(requested, actual) : math.distance(requested.xz, actual.xz);

        internal static bool MatchesCurbSnap(float3 requested, float3 curb, quaternion facing, float3 actual, quaternion rotation)
        {
            float2 forward = math.forward(facing).xz;
            return CurbDistance(requested, actual) <= CurbSnapMeters &&
                math.abs(math.dot(actual.xz - curb.xz, MathUtils.Right(forward))) <= 0.5f &&
                math.dot(forward, math.forward(rotation).xz) > 0f;
        }

        public static Entity BuriedUtility(Entity selected, TypedNetworkKinds wanted,
            Func<Entity, (TypedNetworkKinds Kinds, Entity Underground, Bounds1 Range)> inspect)
        {
            var asset = inspect(selected);
            if (wanted == TypedNetworkKinds.None || asset.Kinds != wanted) return Entity.Null;
            if (asset.Underground != Entity.Null)
            {
                selected = asset.Underground;
                asset = inspect(selected);
            }
            return asset.Kinds == wanted && asset.Range.min < 0f ? selected : Entity.Null;
        }

        public static TypedNetworkKinds UtilityKinds(OsmWay way)
        {
            string location = CityOsm.Tag(way, "location");
            string power = CityOsm.Tag(way, "power");
            string pipe = CityOsm.Tag(way, "man_made");
            string contents = CityOsm.Tag(way, "substance");
            if ((location != null && location != "underground") || (power != null && power != "cable")
                || (pipe != null && pipe != "pipeline") || (pipe == null && contents != null))
                throw new FormatException($"Way {way.Id} needs an underground cable or water or sewage pipe.");
            var kinds = power == "cable" ? TypedNetworkKinds.LowVoltage : TypedNetworkKinds.None;
            if (pipe == "pipeline")
            {
                foreach (string substance in (contents ?? "").Split(';'))
                {
                    switch (substance)
                    {
                        case "water": kinds |= TypedNetworkKinds.Water; break;
                        case "sewage": kinds |= TypedNetworkKinds.Sewage; break;
                        default: throw new FormatException($"Pipe {way.Id} needs substance=water or sewage.");
                    }
                }
            }
            return kinds;
        }

        public static string PlatformMode(OsmNode node)
        {
            string platform = CityOsm.Tag(node, "public_transport");
            string highway = CityOsm.Tag(node, "highway");
            if ((platform != null && platform != "platform") || (highway != null && highway != "bus_stop") || !CityOsm.IsPlatform(node))
                throw new FormatException($"Stop {node.Id} needs a single bus, tram or taxi platform.");
            string selected = highway == "bus_stop" ? "bus" : null;
            foreach (string mode in new[] { "bus", "tram", "taxi" })
            {
                string value = CityOsm.Tag(node, mode);
                if (value == null) continue;
                if (value != "yes" || (selected != null && selected != mode))
                    throw new FormatException($"Stop {node.Id} needs a single bus, tram or taxi platform.");
                selected = mode;
            }
            return selected ?? throw new FormatException($"Specify bus=yes, tram=yes or taxi=yes on platform {node.Id}.");
        }
    }
}
