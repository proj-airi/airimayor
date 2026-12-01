using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.Prefabs;

namespace CS2MCP
{
    internal readonly struct OsmRoadSideFeatures
    {
        internal readonly bool Parking, Trees, Grass, Sidewalk;
        internal readonly float? SidewalkWidth;

        internal OsmRoadSideFeatures(bool parking, bool trees, bool grass, bool sidewalk, float? sidewalkWidth)
        {
            Parking = parking;
            Trees = trees;
            Grass = grass;
            Sidewalk = sidewalk;
            SidewalkWidth = sidewalkWidth;
        }
    }

    internal readonly struct OsmRoadFeatures
    {
        internal readonly bool Lit;
        internal readonly OsmRoadSideFeatures Left, Right;

        internal OsmRoadFeatures(bool lit, OsmRoadSideFeatures left, OsmRoadSideFeatures right)
        {
            Lit = lit;
            Left = left;
            Right = right;
        }

        internal OsmRoadFeatures Reversed() => new OsmRoadFeatures(Lit, Right, Left);
    }

    internal readonly struct OsmRoadSideRequest
    {
        private readonly bool? m_Parking, m_Trees, m_Grass, m_Sidewalk;
        private readonly float? m_Width;

        internal OsmRoadSideRequest(bool? parking, bool? trees, bool? grass, bool? sidewalk, float? width)
        {
            m_Parking = parking;
            m_Trees = trees;
            m_Grass = grass;
            m_Sidewalk = sidewalk;
            m_Width = width;
        }

        internal bool IsEmpty => !m_Parking.HasValue && !m_Trees.HasValue && !m_Grass.HasValue
            && !m_Sidewalk.HasValue && !m_Width.HasValue;

        internal string Mismatch(OsmRoadSideFeatures actual, string side)
        {
            if (Different(m_Parking, actual.Parking)) return "parking:" + side;
            if (Different(m_Trees, actual.Trees)) return "tree_lined:" + side;
            if (Different(m_Grass, actual.Grass)) return "verge:" + side;
            if (Different(m_Sidewalk, actual.Sidewalk)) return "sidewalk:" + side;
            return DifferentWidth(actual) ? "sidewalk:" + side + ":width" : null;
        }

        internal CompositionFlags.Side Apply(CompositionFlags.Side flags, OsmRoadSideFeatures actual)
        {
            flags = Set(flags, CompositionFlags.Side.ParkingSpaces, m_Parking, actual.Parking);
            flags = Set(flags, CompositionFlags.Side.SecondaryBeautification, m_Trees, actual.Trees);
            flags = Set(flags, CompositionFlags.Side.PrimaryBeautification, m_Grass, actual.Grass);
            if (Different(m_Sidewalk, actual.Sidewalk) || DifferentWidth(actual))
                flags ^= CompositionFlags.Side.WideSidewalk;
            return flags;
        }

        private bool DifferentWidth(OsmRoadSideFeatures actual) => m_Width.HasValue
            && (!actual.SidewalkWidth.HasValue || Math.Abs(m_Width.Value - actual.SidewalkWidth.Value) > 0.01f);

        private static bool Different(bool? desired, bool actual) => desired.HasValue && desired.Value != actual;

        private static CompositionFlags.Side Set(CompositionFlags.Side flags, CompositionFlags.Side feature, bool? desired, bool actual)
        {
            if (!Different(desired, actual)) return flags;
            return desired.Value ? flags | feature : flags & ~feature;
        }
    }

    internal readonly struct OsmRoadFeatureRequest
    {
        private readonly bool? m_Lit;
        private readonly OsmRoadSideRequest m_Left, m_Right;
        private readonly bool m_Reverse;

        internal OsmRoadFeatureRequest(bool? lit, OsmRoadSideRequest left, OsmRoadSideRequest right, bool reverse)
        {
            m_Lit = lit;
            m_Left = reverse ? right : left;
            m_Right = reverse ? left : right;
            m_Reverse = reverse;
        }

        internal bool IsEmpty => !m_Lit.HasValue && m_Left.IsEmpty && m_Right.IsEmpty;

        internal string Mismatch(OsmRoadFeatures actual) => m_Lit.HasValue && m_Lit.Value != actual.Lit
            ? "lit" : m_Left.Mismatch(actual.Left, m_Reverse ? "right" : "left")
                ?? m_Right.Mismatch(actual.Right, m_Reverse ? "left" : "right");

        internal CompositionFlags Apply(CompositionFlags flags, OsmRoadFeatures actual)
        {
            if (m_Lit.HasValue && m_Lit.Value != actual.Lit)
            {
                flags.m_General = m_Lit.Value ? flags.m_General | CompositionFlags.General.Lighting
                    : flags.m_General & ~CompositionFlags.General.Lighting;
            }
            flags.m_Left = m_Left.Apply(flags.m_Left, actual.Left);
            flags.m_Right = m_Right.Apply(flags.m_Right, actual.Right);
            return flags;
        }
    }

    internal static class OsmRoadUpgrades
    {
        private const string SoundBarrier = "airimayor:upgrade:sound_barrier:";
        private const string MedianGrass = "airimayor:upgrade:median_grass";
        private const string MedianTrees = "airimayor:upgrade:median_trees";
        private static readonly string[] Sides = { "left", "right", "both" };
        private static readonly HashSet<string> FeatureTags = new HashSet<string>(
            new[] { "lit", "tree_lined", "sidewalk", "verge", SoundBarrier + "left", SoundBarrier + "right", MedianGrass, MedianTrees }
                .Concat(Sides.SelectMany(side => new[]
                {
                    "parking:" + side, "tree_lined:" + side, "sidewalk:" + side, "sidewalk:" + side + ":width",
                    "verge:" + side, "verge:" + side + ":surface"
                })), StringComparer.Ordinal);

        internal static readonly string[] EditableRoadTags = new[]
        {
            "highway", "service", "surface", "oneway", "lanes", "width", "maxspeed", "bridge", "tunnel", "layer", "airimayor:prefab", "name", CityOsm.CurveTag
        }.Concat(FeatureTags).ToArray();

        internal static Dictionary<string, string> Export(CompositionFlags upgrades, OsmRoadFeatures? features)
        {
            var tags = new Dictionary<string, string>(StringComparer.Ordinal);
            if ((upgrades.m_Left & CompositionFlags.Side.SoundBarrier) != 0) tags[SoundBarrier + "left"] = "yes";
            if ((upgrades.m_Right & CompositionFlags.Side.SoundBarrier) != 0) tags[SoundBarrier + "right"] = "yes";
            if ((upgrades.m_General & CompositionFlags.General.PrimaryMiddleBeautification) != 0) tags[MedianGrass] = "yes";
            if ((upgrades.m_General & CompositionFlags.General.SecondaryMiddleBeautification) != 0) tags[MedianTrees] = "yes";
            if (features is OsmRoadFeatures actual)
            {
                tags["lit"] = YesNo(actual.Lit);
                WriteSide(tags, "left", actual.Left);
                WriteSide(tags, "right", actual.Right);
            }
            return tags;
        }

        internal static (CompositionFlags Flags, OsmRoadFeatureRequest Features) Resolve(
            OsmWay way, CompositionFlags previous, bool reverse, Func<CompositionFlags, OsmRoadFeatures> readFeatures)
        {
            var left = ReadSide(way, "left");
            var right = ReadSide(way, "right");
            var request = new OsmRoadFeatureRequest(ReadBool(way, "lit", CityOsm.Tag(way, "lit")), left, right, reverse);
            CompositionFlags flags = previous;
            var leftBarrier = ReadBool(way, SoundBarrier + "left", CityOsm.Tag(way, SoundBarrier + "left"));
            var rightBarrier = ReadBool(way, SoundBarrier + "right", CityOsm.Tag(way, SoundBarrier + "right"));
            flags.m_Left = SetBarrier(flags.m_Left, reverse ? rightBarrier : leftBarrier);
            flags.m_Right = SetBarrier(flags.m_Right, reverse ? leftBarrier : rightBarrier);
            flags.m_General = SetMedian(flags.m_General, CompositionFlags.General.PrimaryMiddleBeautification,
                ReadBool(way, MedianGrass, CityOsm.Tag(way, MedianGrass)));
            flags.m_General = SetMedian(flags.m_General, CompositionFlags.General.SecondaryMiddleBeautification,
                ReadBool(way, MedianTrees, CityOsm.Tag(way, MedianTrees)));
            if (request.IsEmpty) return (flags, request);

            OsmRoadFeatures actual = readFeatures(flags);
            if (request.Mismatch(actual) == null) return (flags, request);
            var candidate = request.Apply(flags, actual);
            string unmet = request.Mismatch(candidate == flags ? actual : readFeatures(candidate));
            if (unmet != null)
                throw new FormatException($"The road asset for way {way.Id} cannot realize {unmet}.");
            return (candidate, request);
        }

        internal static bool OnlyFeatureTagsChanged(OsmWay original, OsmWay way)
        {
            var changed = original.Tags.Keys.Union(way.Tags.Keys)
                .Where(key => CityOsm.Tag(original, key) != CityOsm.Tag(way, key)).ToArray();
            return changed.Length > 0 && changed.All(FeatureTags.Contains);
        }

        private static OsmRoadSideRequest ReadSide(OsmWay way, string side)
        {
            var parking = ReadBool(way, "parking:" + side, ReadSideTag(way, "parking", side));
            var trees = ReadBool(way, "tree_lined:" + side, ReadSideTag(way, "tree_lined", side, directedValues: true));
            var grass = ReadBool(way, "verge:" + side, ReadSideTag(way, "verge", side, directedValues: true));
            string grassSurface = CityOsm.Tag(way, "verge:" + side + ":surface") ?? CityOsm.Tag(way, "verge:both:surface");
            if (grassSurface != null)
            {
                if (grass == false) throw new FormatException($"Remove the verge surface on the {side} of way {way.Id} when removing its verge.");
                if (grassSurface != "grass") throw new FormatException($"The city places grass verges on way {way.Id}.");
                grass = true;
            }
            var sidewalk = ReadBool(way, "sidewalk:" + side, ReadSideTag(way, "sidewalk", side, directedValues: true));
            string sidewalkWidth = CityOsm.Tag(way, "sidewalk:" + side + ":width") ?? CityOsm.Tag(way, "sidewalk:both:width");
            float? width = null;
            if (sidewalkWidth != null)
            {
                if (sidewalk == false) throw new FormatException($"Remove the sidewalk width on the {side} of way {way.Id} when removing its sidewalk.");
                sidewalkWidth = sidewalkWidth.Trim();
                if (sidewalkWidth.EndsWith(" m", StringComparison.Ordinal))
                    sidewalkWidth = sidewalkWidth.Substring(0, sidewalkWidth.Length - 2);
                if (!float.TryParse(sidewalkWidth, NumberStyles.Float, CultureInfo.InvariantCulture, out float meters)
                    || !(meters > 0) || float.IsInfinity(meters))
                    throw new FormatException($"Way {way.Id} needs a positive sidewalk width in meters on the {side}.");
                width = meters;
                sidewalk = true;
            }
            return new OsmRoadSideRequest(parking, trees, grass, sidewalk, width);
        }

        private static void WriteSide(Dictionary<string, string> tags, string side, OsmRoadSideFeatures features)
        {
            tags["parking:" + side] = YesNo(features.Parking);
            tags["tree_lined:" + side] = YesNo(features.Trees);
            tags["verge:" + side] = YesNo(features.Grass);
            if (features.Grass) tags["verge:" + side + ":surface"] = "grass";
            tags["sidewalk:" + side] = YesNo(features.Sidewalk);
            if (features.SidewalkWidth.HasValue)
                tags["sidewalk:" + side + ":width"] = features.SidewalkWidth.Value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string ReadSideTag(OsmWay way, string key, string side, bool directedValues = false)
        {
            string value = CityOsm.Tag(way, key + ":" + side) ?? CityOsm.Tag(way, key + ":both");
            if (value != null || !directedValues) return value;
            switch (CityOsm.Tag(way, key))
            {
                case null: return null;
                case "no": return "no";
                case "both": return "yes";
                case "left": return YesNo(side == "left");
                case "right": return YesNo(side == "right");
                default: throw new FormatException($"Way {way.Id} needs {key}=left, right, both, or no, or a tag for each desired side.");
            }
        }

        private static bool? ReadBool(OsmWay way, string key, string value)
        {
            switch (value)
            {
                case null: return null;
                case "yes": return true;
                case "no": return false;
                default: throw new FormatException($"Way {way.Id} needs yes or no for {key}.");
            }
        }

        private static string YesNo(bool yes) => yes ? "yes" : "no";

        private static CompositionFlags.Side SetBarrier(CompositionFlags.Side flags, bool? enabled)
        {
            if (!enabled.HasValue) return flags;
            return enabled.Value ? flags | CompositionFlags.Side.SoundBarrier : flags & ~CompositionFlags.Side.SoundBarrier;
        }

        private static CompositionFlags.General SetMedian(CompositionFlags.General flags, CompositionFlags.General feature, bool? enabled)
        {
            if (!enabled.HasValue) return flags;
            return enabled.Value ? flags | feature : flags & ~feature;
        }
    }
}
