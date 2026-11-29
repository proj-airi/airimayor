using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Mathematics;
using Unity.Mathematics;

namespace CS2MCP
{
    internal sealed class CityOsmFileEdit
    {
        private readonly List<CityOsmEditItem> m_Changes;
        private readonly HashSet<(OsmKind Kind, long Id)> m_References;
        private readonly HashSet<long> m_ConnectedNodes;
        private readonly List<float4> m_ZonePaintBounds = new List<float4>();

        internal bool IsEmpty => m_Changes.Count == 0;
        internal float4 Bounds { get; }

        internal CityOsmFileEdit(OsmDocument baseline, OsmDocument draft, float4 mapBounds)
        {
            CityOsmFile.RequireEditable(draft);
            m_Changes = Changes(baseline, draft);
            m_References = new HashSet<(OsmKind, long)>();
            m_ConnectedNodes = new HashSet<long>();
            foreach (var change in m_Changes)
            {
                OsmElement element = change.Original ?? change.Edited;
                m_References.Add((element.Kind, element.Id));
                if (element is OsmNode)
                    m_ConnectedNodes.Add(element.Id);
                else if (element is OsmWay way && CityOsm.IsLinearWay(way))
                {
                    var affected = Nodes(change.Original as OsmWay);
                    affected.SymmetricExceptWith(Nodes(change.Edited as OsmWay));
                    m_ConnectedNodes.UnionWith(affected);
                }
            }

            AddConnectedWays(baseline, m_References);
            AddConnectedWays(draft, m_References);
            AddRelations(baseline);
            AddRelations(draft);
            AddDependencies(baseline, draft);
            AddZonePaintBounds(baseline);
            AddZonePaintBounds(draft);

            if (m_Changes.Any(change => CityOsmTransit.IsRoute(change.Original) || CityOsmTransit.IsRoute(change.Edited)))
            {
                Bounds = mapBounds;
                return;
            }
            var extent = new Bounds2(float.PositiveInfinity, float.NegativeInfinity);
            Measure(baseline, null, ref extent);
            Measure(draft, baseline, ref extent);
            Bounds = math.any(extent.min > extent.max) ? mapBounds
                : new float4(math.max(extent.min - 16f, mapBounds.xy), math.min(extent.max + 16f, mapBounds.zw));
            if (!CityOsmFile.ValidBounds(Bounds))
                throw new FormatException("The map change lies outside the city map.");
        }

        internal string Conflict(OsmDocument expected, OsmDocument current)
        {
            var references = new HashSet<(OsmKind Kind, long Id)>(m_References);
            AddConnectedWays(current, references);
            AddPaintedZones(expected, references);
            AddPaintedZones(current, references);
            foreach (var key in references.OrderBy(key => key.Kind).ThenBy(key => key.Id))
            {
                if (!SameNativeFeature(expected.Find(key.Kind, key.Id), current.Find(key.Kind, key.Id)))
                    return Reference(key.Kind, key.Id);
            }
            return null;
        }

        internal OsmDocument Apply(OsmDocument current)
        {
            var result = current.Copy();
            foreach (var change in m_Changes)
            {
                if (change.Edited == null)
                {
                    result.Remove(change.Original.Kind, change.Original.Id);
                    continue;
                }
                OsmElement edited = change.Edited.Copy();
                OsmElement original = change.Original;
                if (original is OsmWay old && CityOsm.IsLinearWay(old) && CityOsm.Tag(original, "layer") == CityOsm.Tag(edited, "layer"))
                {
                    string layer = CityOsm.Tag(current.Ways[edited.Id], "layer");
                    if (layer == null) edited.Tags.Remove("layer");
                    else edited.Tags["layer"] = layer;
                }
                result.Put(edited);
            }
            result.Validate();
            return result;
        }

        internal static object Summary(OsmDocument before, OsmDocument after)
        {
            var changes = Changes(before, after);
            return new
            {
                created = changes.Count(change => change.Original == null),
                modified = changes.Count(change => change.Original != null && change.Edited != null),
                deleted = changes.Count(change => change.Edited == null),
                references = changes.Take(24).Select(change =>
                {
                    OsmElement element = change.Edited ?? change.Original;
                    return Reference(element.Kind, element.Id);
                }).ToArray(),
                truncated = changes.Count > 24,
            };
        }

        private static List<CityOsmEditItem> Changes(OsmDocument before, OsmDocument after)
        {
            var result = new List<CityOsmEditItem>();
            foreach (OsmElement original in before.Elements)
            {
                OsmElement edited = after.Find(original.Kind, original.Id);
                if (!SameDraftFeature(original, edited)) result.Add(new CityOsmEditItem(original, edited));
            }
            foreach (OsmElement edited in after.Elements)
            {
                if (before.Find(edited.Kind, edited.Id) == null) result.Add(new CityOsmEditItem(null, edited));
            }
            return result;
        }

        internal static bool SameDraftFeature(OsmElement original, OsmElement edited)
        {
            if (original is OsmNode before && edited is OsmNode after)
                return CityOsmEdit.SameNodePosition(before, after) && SameTags(before, after, "ele");
            return original.SameContent(edited);
        }

        private static bool SameNativeFeature(OsmElement expected, OsmElement current)
        {
            if (expected == null) return current == null;
            if (expected is OsmWay way && current is OsmWay other && CityOsm.IsLinearWay(way))
                return way.NodeIds.SequenceEqual(other.NodeIds) && SameTags(way, other, "layer");
            return expected.SameContent(current);
        }

        private static bool SameTags(OsmElement first, OsmElement second, string except) =>
            first.Tags.Count(pair => pair.Key != except) == second.Tags.Count(pair => pair.Key != except)
            && first.Tags.All(pair => pair.Key == except || CityOsm.Tag(second, pair.Key) == pair.Value);

        private static HashSet<long> Nodes(OsmWay way) =>
            way == null ? new HashSet<long>() : new HashSet<long>(way.NodeIds);

        private void AddConnectedWays(OsmDocument document, HashSet<(OsmKind Kind, long Id)> references)
        {
            if (m_ConnectedNodes.Count == 0) return;
            foreach (OsmWay way in document.Ways.Values)
                if (way.NodeIds.Any(m_ConnectedNodes.Contains)) references.Add((OsmKind.Way, way.Id));
        }

        private void AddRelations(OsmDocument document)
        {
            foreach (OsmRelation relation in document.Relations.Values)
                if (CityOsm.Tag(relation, "site") == "operational_area"
                    && relation.Members.Any(member => m_References.Contains((member.Kind, member.Id))))
                    m_References.Add((OsmKind.Relation, relation.Id));
        }

        private void AddZonePaintBounds(OsmDocument document)
        {
            foreach (var key in m_References)
            {
                if (key.Kind != OsmKind.Way || !document.Ways.TryGetValue(key.Id, out var way)
                    || CityOsm.Tag(way, CityOsmAreas.Zone) == null) continue;
                var bounds = new Bounds2(float.PositiveInfinity, float.NegativeInfinity);
                foreach (long id in way.NodeIds) bounds |= CityOsm.Position(document.Nodes[id]).xz;
                m_ZonePaintBounds.Add(new float4(bounds.min, bounds.max));
            }
        }

        private void AddPaintedZones(OsmDocument document, HashSet<(OsmKind Kind, long Id)> references)
        {
            if (m_ZonePaintBounds.Count == 0) return;
            foreach (OsmWay way in document.Ways.Values)
            {
                if (CityOsm.Tag(way, CityOsmAreas.Zone) == null) continue;
                float2[] ring = way.NodeIds.Take(way.NodeIds.Count - 1)
                    .Select(id => CityOsm.Position(document.Nodes[id]).xz).ToArray();
                if (ring.Length < 3 || !m_ZonePaintBounds.Any(bounds => CityOsmAreas.Intersects(ring, bounds))) continue;
                references.Add((OsmKind.Way, way.Id));
                foreach (long id in way.NodeIds) references.Add((OsmKind.Node, id));
            }
        }

        private void AddDependencies(OsmDocument baseline, OsmDocument draft)
        {
            var pending = new Queue<(OsmKind Kind, long Id)>(m_References);
            while (pending.Count > 0)
            {
                var key = pending.Dequeue();
                AddReferences(baseline.Find(key.Kind, key.Id));
                AddReferences(draft.Find(key.Kind, key.Id));
            }

            void AddReferences(OsmElement element)
            {
                if (element is OsmWay way)
                {
                    foreach (long id in way.NodeIds) Include(OsmKind.Node, id);
                    IncludeWay(CityOsm.Tag(way, "airimayor:frontage"));
                }
                else if (element is OsmRelation relation)
                {
                    foreach (OsmMember member in relation.Members) Include(member.Kind, member.Id);
                }
                else if (element is OsmNode node)
                {
                    IncludeWay(CityOsm.Tag(node, "airimayor:station"));
                    IncludeWay(CityOsm.Tag(node, "airimayor:connection_facility"));
                }
            }

            void IncludeWay(string value)
            {
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                    Include(OsmKind.Way, id);
            }

            void Include(OsmKind kind, long id)
            {
                if (m_References.Add((kind, id))) pending.Enqueue((kind, id));
            }
        }

        private void Measure(OsmDocument source, OsmDocument baseline, ref Bounds2 extent)
        {
            var document = new OsmDocument();
            var previous = new OsmDocument();
            foreach (var key in m_References)
            {
                OsmElement feature = source.Find(key.Kind, key.Id);
                if (feature != null) document.Put(feature);
                if (baseline?.Find(key.Kind, key.Id) is OsmElement original) previous.Put(original);
            }
            foreach (OsmNode node in document.Nodes.Values) extent |= CityOsm.Position(node).xz;
            foreach (CityOsmRoad road in CityOsm.Import(document, baseline == null ? null : previous).Roads)
                foreach (RoadPath curve in road.Sections.SelectMany(section => section.Curves))
                    extent |= MathUtils.Bounds(new Bezier4x2(curve.A.xz, curve.B.xz, curve.C.xz, curve.D.xz));
        }

        private static string Reference(OsmKind kind, long id) =>
            kind.ToString().ToLowerInvariant() + "/" + id.ToString(CultureInfo.InvariantCulture);
    }
}
