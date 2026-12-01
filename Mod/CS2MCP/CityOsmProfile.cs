using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CS2MCP
{
    internal static class CityOsmProfile
    {
        private const string EntityTag = "airimayor:entity";
        private const string FacilityTag = "airimayor:facility";
        private const string StationTag = "airimayor:station";
        private const string WaypointTag = "airimayor:waypoint";
        private const long FirstStopAreaId = 1L << 55;
        private static readonly string[] NativeTags =
        {
            EntityTag, FacilityTag, StationTag, WaypointTag, CityOsmTransit.RequiredBounds,
            "airimayor:ends", "airimayor:pose", "airimayor:block", "airimayor:cells", "airimayor:incomplete"
        };

        internal static OsmDocument Publish(OsmDocument native)
        {
            OsmDocument map = native.Copy();
            var hiddenNodes = new HashSet<long>();
            var facilities = native.Ways.Values.Where(way => way.Tags.ContainsKey("building") && way.Tags.ContainsKey(EntityTag))
                .ToDictionary(way => way.Tags[EntityTag]);

            foreach (OsmRelation relation in map.Relations.Values)
            {
                if (CityOsmTransit.IsRoute(relation))
                {
                    for (int index = relation.Members.Count - 1; index >= 0; index--)
                    {
                        OsmMember member = relation.Members[index];
                        if (!IsWaypoint(native, member)) continue;
                        relation.Members.RemoveAt(index);
                        hiddenNodes.Add(member.Id);
                    }
                }
                else if (IsOperationalSite(relation))
                {
                    int index = relation.Members.FindIndex(member => member.Role == "owner" && member.Kind == OsmKind.Node);
                    if (index < 0) continue;
                    OsmMember owner = relation.Members[index];
                    string entity = CityOsm.Tag(native.Find(OsmKind.Node, owner.Id), FacilityTag);
                    if (entity == null || !facilities.TryGetValue(entity, out OsmWay building)) continue;
                    relation.Members[index] = new OsmMember(OsmKind.Way, building.Id, owner.Role);
                    hiddenNodes.Add(owner.Id);
                }
            }

            if (hiddenNodes.Count != 0)
            {
                hiddenNodes.ExceptWith(map.Ways.Values.SelectMany(way => way.NodeIds));
                hiddenNodes.ExceptWith(map.Relations.Values.SelectMany(relation => relation.Members)
                    .Where(member => member.Kind == OsmKind.Node).Select(member => member.Id));
                foreach (long id in hiddenNodes) map.Nodes.Remove(id);
            }

            AddStopAreas(native, map);
            foreach (OsmElement element in map.Elements)
            {
                foreach (string tag in NativeTags) element.Tags.Remove(tag);
                element.Tags.Remove(CityOsm.CurveTag);
            }
            return map;
        }

        internal static OsmDocument Compile(OsmDocument baseline, OsmDocument draft)
        {
            OsmDocument published = Publish(baseline);
            OsmDocument native = draft.Copy();
            foreach (OsmElement element in native.Elements)
            {
                OsmElement original = baseline.Find(element.Kind, element.Id);
                OsmElement visible = published.Find(element.Kind, element.Id);
                if (original != null && visible == null)
                    throw new FormatException($"{element.Kind} {element.Id} is reserved by the city. Give new map elements unused negative IDs.");
                foreach (string key in NativeTags)
                {
                    if (element.Tags.ContainsKey(key))
                        throw new FormatException($"{element.Kind} {element.Id} cannot set '{key}'. Use the references in city.osm.");
                    RestoreTag(element, original, key);
                }
                if (!element.Tags.ContainsKey(CityOsm.CurveTag)) RestoreTag(element, original, CityOsm.CurveTag);
                if (element is OsmWay && CityOsm.Tag(visible, "public_transport") == "station"
                    && CityOsm.Tag(original, "public_transport") != "station")
                {
                    if (CityOsm.Tag(element, "public_transport") != "station")
                        throw new FormatException($"The city supplies the station classification for way {element.Id}. Edit its building or platforms.");
                    element.Tags.Remove("public_transport");
                    RestoreTag(element, original, "public_transport");
                }
            }

            foreach (OsmRelation visible in published.Relations.Values)
            {
                baseline.Relations.TryGetValue(visible.Id, out OsmRelation original);
                native.Relations.TryGetValue(visible.Id, out OsmRelation edited);
                if (original == null)
                {
                    RequireDerivedRelation(draft, visible, edited);
                    native.Relations.Remove(visible.Id);
                }
                else if (!visible.Members.SequenceEqual(original.Members))
                {
                    if (IsOperationalSite(original))
                    {
                        RequireDerivedRelation(draft, visible, edited);
                        if (visible.Members.Any(member => member.Role == "perimeter" && draft.Find(member.Kind, member.Id) == null))
                            throw new FormatException($"Operational site {visible.Id} needs its existing perimeter. Edit the perimeter to expand the area.");
                        native.Relations[original.Id] = (OsmRelation)original.Copy();
                    }
                    else if (edited == null)
                    {
                        continue;
                    }
                    else if (edited.Members.SequenceEqual(visible.Members))
                    {
                        edited.Members.Clear();
                        edited.Members.AddRange(original.Members);
                    }

                    foreach (OsmMember member in original.Members)
                    {
                        if (member.Kind == OsmKind.Node && !published.Nodes.ContainsKey(member.Id) && !native.Nodes.ContainsKey(member.Id))
                            native.Nodes.Add(member.Id, (OsmNode)baseline.Nodes[member.Id].Copy());
                    }
                }
            }

            native.Validate();
            return native;
        }

        private static void RestoreTag(OsmElement element, OsmElement original, string key)
        {
            string value = CityOsm.Tag(original, key);
            if (value != null) element.Tags.Add(key, value);
        }

        private static void RequireDerivedRelation(OsmDocument draft, OsmRelation published, OsmRelation edited)
        {
            var remaining = (OsmRelation)published.Copy();
            remaining.Members.RemoveAll(member => draft.Find(member.Kind, member.Id) == null);
            if (remaining.SameContent(edited) || (edited == null && remaining.Members.Count < published.Members.Count)) return;
            throw new FormatException($"The city supplies relation {published.Id}. Edit its mapped features to change it.");
        }

        private static bool IsWaypoint(OsmDocument document, OsmMember member) =>
            member.Kind == OsmKind.Node && member.Role == "via" && CityOsm.Tag(document.Find(OsmKind.Node, member.Id), WaypointTag) == "yes";

        private static bool IsOperationalSite(OsmRelation relation) => CityOsm.Tag(relation, "site") == "operational_area";

        private static void AddStopAreas(OsmDocument native, OsmDocument map)
        {
            var platforms = native.Nodes.Values.Where(node => CityOsm.IsPlatform(node) && node.Tags.ContainsKey(StationTag))
                .GroupBy(node => node.Tags[StationTag]);
            foreach (var group in platforms)
            {
                if (!long.TryParse(group.Key, NumberStyles.None, CultureInfo.InvariantCulture, out long stationId)
                    || stationId < 1 || stationId > CityOsm.NativeId(int.MaxValue)
                    || !map.Ways.TryGetValue(stationId, out OsmWay station) || !station.Tags.ContainsKey("building")) continue;
                long relationId = FirstStopAreaId + stationId;
                if (map.Relations.ContainsKey(relationId)) throw new FormatException($"Relation {relationId} is reserved for station {stationId}.");
                var area = new OsmRelation(relationId);
                area.Tags.Add("type", "public_transport");
                area.Tags.Add("public_transport", "stop_area");
                string name = CityOsm.Tag(station, "name");
                if (name != null) area.Tags.Add("name", name);
                station.Tags["public_transport"] = "station";
                area.Members.Add(new OsmMember(OsmKind.Way, stationId, ""));
                area.Members.AddRange(group.Select(platform => new OsmMember(OsmKind.Node, platform.Id, "platform")));
                map.Relations.Add(relationId, area);
            }
        }
    }
}
