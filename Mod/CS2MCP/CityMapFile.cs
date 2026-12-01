using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace CS2MCP
{
    internal sealed class CityOsmFileSubmission
    {
        internal Guid CityLoadId { get; set; }
        internal OsmDocument Baseline { get; set; }
        internal OsmDocument Draft { get; set; }
        internal bool Preview { get; set; }
        internal string TerrainRevision { get; set; }
        internal Func<bool> IsCurrent { get; set; }
        internal Action<OsmDocument, OsmDocument, bool> Observe { get; set; }
    }

    internal sealed class CityMapFile
    {
        internal const string Name = "city.osm";
        private static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false, true);
        private static readonly TimeSpan s_Settle = TimeSpan.FromMilliseconds(400);
        private OsmDocument m_Baseline;
        private (long Length, DateTime Written)? m_Stamp;
        private (long Length, DateTime Written)? m_CheckedStamp;
        private DateTime m_Due;
        private (OsmDocument Baseline, OsmDocument Draft)? m_Partial;

        internal CityMapFile(string directory) => DirectoryPath = directory;

        internal string DirectoryPath { get; }
        internal string Path => System.IO.Path.Combine(DirectoryPath, Name);
        internal bool Ready => m_Baseline != null;
        internal OsmWay PublishedWay(long wayId) => (OsmWay)m_Baseline?.Find(OsmKind.Way, wayId);

        internal bool Publish(OsmDocument map)
        {
            Directory.CreateDirectory(DirectoryPath);
            if (!WriteMap(CityOsmProfile.Publish(map).Write(), expected: null))
                return false;
            m_Baseline = map;
            return true;
        }

        internal bool PublishApplied(OsmDocument draft, string submitted, OsmDocument beforeScope, OsmDocument observedScope)
        {
            var replacements = ActualChanges(draft, beforeScope, observedScope);
            OsmDocument updated = m_Baseline.Copy();
            foreach (var item in replacements)
            {
                if (item.Value == null) updated.Remove(item.Key.Kind, item.Key.Id);
                else updated.Put(item.Value.Copy());
            }
            updated.Validate();
            OsmDocument saved = OsmDocument.Read(XmlText(submitted));
            OsmDocument projected = CityOsmProfile.Publish(updated);
            string text = RewriteElements(submitted, ProjectedChanges(saved, projected, replacements.Keys));
            if (!WriteMap(text, submitted)) return false;
            m_Baseline = updated;
            m_Partial = null;
            return true;
        }

        internal (OsmDocument Baseline, OsmDocument Draft, string Text)? TakeSavedEdit(DateTime now)
        {
            if (now < m_Due)
                return null;
            m_Due = now + s_Settle;
            var stamp = Stamp();
            if (stamp != m_Stamp)
            {
                m_Stamp = stamp;
                return null;
            }
            if (!stamp.HasValue || stamp == m_CheckedStamp)
                return null;
            string text = ReadText();
            if (Stamp() != stamp)
                return null;
            m_CheckedStamp = stamp;
            OsmDocument draft = CityOsmProfile.Compile(m_Baseline, OsmDocument.Read(XmlText(text)));
            if (m_Partial.HasValue && RetainsAttemptedEdit(m_Partial.Value, draft))
                throw new FormatException("An earlier edit changed the city. Remove or revise its attempted changes before saving again.");
            return (m_Baseline, draft, text);
        }

        internal bool Matches(string text) => File.Exists(Path) &&
            string.Equals(text, ReadText(), StringComparison.Ordinal);

        internal void HoldAttempt(OsmDocument baseline, OsmDocument draft) => m_Partial = (baseline, draft);

        internal static bool Changed(OsmDocument before, OsmDocument after) =>
            before.Elements.Any(element => !element.SameContent(after.Find(element.Kind, element.Id)))
            || after.Elements.Any(element => before.Find(element.Kind, element.Id) == null);

        private static bool RetainsAttemptedEdit((OsmDocument Baseline, OsmDocument Draft) previous, OsmDocument current) =>
            previous.Draft.Elements.Any(element =>
                (previous.Baseline.Find(element.Kind, element.Id) is not OsmElement before
                    || !CityOsmFileEdit.SameDraftFeature(before, element))
                && CityOsmFileEdit.SameDraftFeature(element, current.Find(element.Kind, element.Id)))
            || previous.Baseline.Elements.Any(element =>
                previous.Draft.Find(element.Kind, element.Id) == null
                && current.Find(element.Kind, element.Id) == null);

        private (long Length, DateTime Written)? Stamp()
        {
            var file = new FileInfo(Path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : ((long, DateTime)?)null;
        }

        private string ReadText() => s_Utf8.GetString(File.ReadAllBytes(Path));

        private static string XmlText(string text) => text.Length > 0 && text[0] == '\ufeff' ? text.Substring(1) : text;

        private Dictionary<(OsmKind Kind, long Id), OsmElement> ActualChanges(OsmDocument draft,
            OsmDocument beforeScope, OsmDocument observedScope)
        {
            var replacements = new Dictionary<(OsmKind, long), OsmElement>();
            foreach (OsmElement observed in observedScope.Elements)
            {
                if (!IsPartialRoute(observed) && !observed.SameContent(beforeScope.Find(observed.Kind, observed.Id)))
                    Include(observed);
            }
            foreach (OsmElement before in beforeScope.Elements)
            {
                if (!IsPartialRoute(before) && observedScope.Find(before.Kind, before.Id) == null)
                    replacements[(before.Kind, before.Id)] = null;
            }
            foreach (OsmElement original in m_Baseline.Elements)
            {
                if (!CityOsmFileEdit.SameDraftFeature(original, draft.Find(original.Kind, original.Id)))
                    Restore(original.Kind, original.Id);
            }
            foreach (OsmElement element in draft.Elements)
            {
                if (m_Baseline.Find(element.Kind, element.Id) == null) Restore(element.Kind, element.Id);
            }
            return replacements;

            void Restore(OsmKind kind, long id)
            {
                if (replacements.ContainsKey((kind, id))) return;
                OsmElement observed = observedScope.Find(kind, id);
                if (observed != null && !IsPartialRoute(observed))
                    Include(observed);
                else
                    replacements[(kind, id)] = m_Baseline.Find(kind, id);
            }

            void Include(OsmElement element)
            {
                if (replacements.ContainsKey((element.Kind, element.Id))) return;
                replacements.Add((element.Kind, element.Id), element);
                if (element is OsmWay way)
                {
                    foreach (long node in way.NodeIds) IncludeDependency(OsmKind.Node, node);
                }
                else if (element is OsmRelation relation)
                {
                    foreach (OsmMember member in relation.Members) IncludeDependency(member.Kind, member.Id);
                }
            }

            void IncludeDependency(OsmKind kind, long id)
            {
                OsmElement observed = observedScope.Find(kind, id);
                if (observed != null && !observed.SameContent(m_Baseline.Find(kind, id))) Include(observed);
            }
        }

        private static bool IsPartialRoute(OsmElement element) =>
            CityOsm.Tag(element, CityOsmTransit.RequiredBounds) != null;

        private static Dictionary<(OsmKind Kind, long Id), OsmElement> ProjectedChanges(OsmDocument saved, OsmDocument projected,
            IEnumerable<(OsmKind Kind, long Id)> affected)
        {
            var changes = affected.ToDictionary(key => key, key => projected.Find(key.Kind, key.Id));
            foreach (OsmElement element in projected.Elements)
                if (!CityOsmFileEdit.SameDraftFeature(element, saved.Find(element.Kind, element.Id)))
                    changes[(element.Kind, element.Id)] = element;
            foreach (OsmElement element in saved.Elements)
                if (projected.Find(element.Kind, element.Id) == null)
                    changes[(element.Kind, element.Id)] = null;
            return changes;
        }

        private static string RewriteElements(string submitted, Dictionary<(OsmKind Kind, long Id), OsmElement> replacements)
        {
            if (replacements.Count == 0) return submitted;
            string xml = XmlText(submitted);
            string newline = xml.Contains("\r\n") ? "\r\n" : "\n";
            var starts = new List<int> { 0 };
            for (int i = 0; i < xml.Length; i++)
            {
                if (xml[i] == '\n' || (xml[i] == '\r' && (i + 1 == xml.Length || xml[i + 1] != '\n')))
                    starts.Add(i + 1);
            }
            var output = new StringBuilder(submitted.Length);
            if (xml.Length != submitted.Length) output.Append('\ufeff');
            var remaining = new Dictionary<(OsmKind Kind, long Id), OsmElement>(replacements);
            using var input = new StringReader(xml);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var line = (IXmlLineInfo)reader;
            int copied = 0;
            while (reader.Read())
            {
                if (reader.Depth == 0 && reader.NodeType == XmlNodeType.EndElement)
                {
                    int start = Position() - 2;
                    output.Append(xml, copied, start - copied);
                    AppendNew();
                    copied = start;
                    break;
                }
                if (reader.Depth == 0 && reader.NodeType == XmlNodeType.Element && reader.IsEmptyElement
                    && remaining.Values.Any(element => element != null))
                {
                    int end = TagEnd(xml, Position()) - 2;
                    output.Append(xml, copied, end - copied).Append('>').Append(newline);
                    AppendNew();
                    output.Append("</osm>");
                    copied = end + 2;
                    break;
                }
                if (reader.Depth != 1 || reader.NodeType != XmlNodeType.Element
                    || (reader.Name != "node" && reader.Name != "way" && reader.Name != "relation")) continue;
                var key = (OsmXml.ParseKind(XName.Get(reader.Name)), long.Parse(reader.GetAttribute("id"), CultureInfo.InvariantCulture));
                if (!remaining.TryGetValue(key, out var replacement) && reader.GetAttribute("action") != "delete") continue;
                remaining.Remove(key);

                int first = Position() - 1;
                int indentStart = starts[line.LineNumber - 1];
                string indent = xml.Substring(indentStart, first - indentStart);
                if (indent.Any(character => !char.IsWhiteSpace(character))) indent = "";
                if (!reader.IsEmptyElement)
                    while (reader.Read() && (reader.Depth != 1 || reader.NodeType != XmlNodeType.EndElement)) { }
                output.Append(xml, copied, first - copied);
                if (replacement != null) AppendFeature(replacement, indent);
                copied = TagEnd(xml, Position());
            }
            output.Append(xml, copied, xml.Length - copied);
            return output.ToString();

            int Position() => starts[line.LineNumber - 1] + line.LinePosition - 1;

            void AppendFeature(OsmElement element, string indent)
            {
                string feature = OsmXml.WriteElement(element).ToString().Replace("\r\n", "\n");
                output.Append(feature.Replace("\n", newline + indent));
            }

            void AppendNew()
            {
                foreach (OsmElement element in remaining.Values.Where(value => value != null)
                    .OrderBy(value => value.Kind).ThenBy(value => value.Id))
                {
                    output.Append("  ");
                    AppendFeature(element, "  ");
                    output.Append(newline);
                }
            }
        }

        private static int TagEnd(string xml, int start)
        {
            char quote = '\0';
            for (int i = start; i < xml.Length; i++)
            {
                char character = xml[i];
                if (quote != '\0')
                {
                    if (character == quote) quote = '\0';
                }
                else if (character == '\'' || character == '"') quote = character;
                else if (character == '>') return i + 1;
            }
            throw new FormatException("The saved city map has an incomplete XML element.");
        }

        private bool WriteMap(string text, string expected)
        {
            if (expected == null && File.Exists(Path))
                return false;
            byte[] bytes = s_Utf8.GetBytes(text);
            using (var file = new FileStream(Path, expected == null ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, FileShare.None))
            {
                if (expected != null)
                {
                    using var reader = new StreamReader(file, s_Utf8, false, 4096, true);
                    if (!string.Equals(expected, reader.ReadToEnd(), StringComparison.Ordinal))
                        return false;
                    if (string.Equals(expected, text, StringComparison.Ordinal))
                        return true;
                }
                file.Position = 0;
                file.Write(bytes, 0, bytes.Length);
                file.SetLength(bytes.Length);
            }
            m_Stamp = m_CheckedStamp = Stamp();
            return true;
        }
    }
}
