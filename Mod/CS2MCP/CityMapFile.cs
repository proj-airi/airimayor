using System;
using System.IO;
using System.Linq;
using System.Text;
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
        private const string Status = "airimayor:status";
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

        internal bool Publish(OsmDocument map, string status, string expected = null)
        {
            Directory.CreateDirectory(DirectoryPath);
            if (WriteWithNote(map, status, expected) == null)
                return false;
            m_Baseline = map;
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
            if (!stamp.HasValue)
            {
                WriteWithNote(m_Baseline, "Map restored from the last game read.", expected: null);
                return null;
            }

            if (stamp == m_CheckedStamp)
                return null;
            string text = File.ReadAllText(Path, s_Utf8);
            if (Stamp() != stamp)
                return null;
            m_CheckedStamp = stamp;
            OsmDocument draft = OsmDocument.Read(text);
            if (m_Partial.HasValue && RetainsAttemptedEdit(m_Partial.Value, draft))
            {
                Reject(draft, text, "An earlier edit changed the city. Remove or revise its attempted changes before saving again.");
                return null;
            }
            string pending;
            try
            {
                pending = WriteWithNote(draft, "Checking saved changes in the game.", text);
            }
            catch (IOException)
            {
                m_CheckedStamp = null;
                throw;
            }
            return pending == null ? ((OsmDocument, OsmDocument, string)?)null : (m_Baseline, draft, pending);
        }

        internal bool Matches(string text) => File.Exists(Path) &&
            string.Equals(text, File.ReadAllText(Path, s_Utf8), StringComparison.Ordinal);

        internal void Reject(OsmDocument draft, string submitted, string message) =>
            WriteWithNote(draft, message, submitted);

        internal void HoldAttempt(OsmDocument baseline, OsmDocument draft) => m_Partial = (baseline, draft);

        internal static bool Changed(OsmDocument before, OsmDocument after) =>
            before.Elements.Any(element => !element.SameContent(after.Find(element.Kind, element.Id)))
            || after.Elements.Any(element => before.Find(element.Kind, element.Id) == null);

        private static bool RetainsAttemptedEdit((OsmDocument Baseline, OsmDocument Draft) previous, OsmDocument current) =>
            previous.Draft.Elements.Any(element =>
                !element.SameContent(previous.Baseline.Find(element.Kind, element.Id))
                && element.SameContent(current.Find(element.Kind, element.Id)))
            || previous.Baseline.Elements.Any(element =>
                previous.Draft.Find(element.Kind, element.Id) == null
                && current.Find(element.Kind, element.Id) == null);

        private (long Length, DateTime Written)? Stamp()
        {
            var file = new FileInfo(Path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : ((long, DateTime)?)null;
        }

        private string WriteWithNote(OsmDocument map, string message, string expected)
        {
            map.Headers.RemoveAll(header => header.Name == "note" && (string)header.Attribute("role") == Status);
            map.Headers.Insert(0, new XElement("note", new XAttribute("role", Status), message));
            string text = map.Write();
            if (expected == null && File.Exists(Path))
                return null;
            byte[] bytes = s_Utf8.GetBytes(text);
            using (var file = new FileStream(Path, expected == null ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, FileShare.None))
            {
                if (expected != null)
                {
                    using var reader = new StreamReader(file, s_Utf8, true, 4096, true);
                    if (!string.Equals(expected, reader.ReadToEnd(), StringComparison.Ordinal))
                        return null;
                }
                file.Position = 0;
                file.Write(bytes, 0, bytes.Length);
                file.SetLength(bytes.Length);
            }
            m_Stamp = m_CheckedStamp = Stamp();
            return text;
        }
    }
}
