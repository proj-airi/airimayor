using CS2MCP;
using System.Text;
using Xunit;

namespace airimayor.Tests;

public sealed class CityMapFileTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 1, 1);
    private const string Initial = """
        <osm version="0.6">
          <node id="1" lat="0" lon="0">
            <tag k="name" v="Old" />
          </node>
          <node id="99" lat="1" lon="1" />
          <relation id="100">
            <member type="node" ref="1" role="platform" />
            <member type="node" ref="99" role="platform" />
            <tag k="type" v="route" />
          </relation>
        </osm>
        """;
    private readonly DirectoryInfo m_Temp = Directory.CreateTempSubdirectory();
    private readonly CityMapFile m_File;

    public CityMapFileTests()
    {
        m_File = new CityMapFile(Path.Combine(m_Temp.FullName, "city"));
        m_File.Publish(OsmDocument.Read(Initial));
    }

    [Fact]
    public void ReadsSettledSavedChangesWithoutRewritingTheFile()
    {
        string saved = Initial.Replace("Old", "Updated");
        File.WriteAllText(m_File.Path, saved);
        Assert.Null(m_File.TakeSavedEdit(Start));
        var edit = Assert.IsType<(OsmDocument Baseline, OsmDocument Draft, string Text)>(
            m_File.TakeSavedEdit(Start.AddSeconds(1)));
        Assert.Equal("Old", edit.Baseline.Nodes[1].Tags["name"]);
        Assert.Equal("Updated", edit.Draft.Nodes[1].Tags["name"]);
        Assert.True(m_File.Matches(edit.Text));
        Assert.Equal(saved, File.ReadAllText(m_File.Path));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(2)));
        Assert.Single(Directory.GetFiles(m_File.DirectoryPath));
    }

    [Fact]
    public void PreservesNewerBytesAndRejectsFormattingOnlyReplaysOfAPartialEdit()
    {
        File.WriteAllText(m_File.Path, Initial.Replace("Old", "Updated"));
        m_File.TakeSavedEdit(Start);
        var edit = m_File.TakeSavedEdit(Start.AddSeconds(1)).Value;
        m_File.HoldAttempt(edit.Baseline, edit.Draft);

        string newer = Initial.Replace("Old", "Updated") + "\n";
        File.WriteAllText(m_File.Path, newer, new UTF8Encoding(true));
        byte[] expected = File.ReadAllBytes(m_File.Path);
        Assert.False(m_File.PublishApplied(edit.Draft, edit.Text, OsmDocument.Read(Initial), OsmDocument.Read(newer)));
        Assert.Equal(expected, File.ReadAllBytes(m_File.Path));

        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(2)));
        Assert.Throws<FormatException>(() => m_File.TakeSavedEdit(Start.AddSeconds(3)));
        Assert.Equal(expected, File.ReadAllBytes(m_File.Path));
    }

    [Fact]
    public void MalformedSavedXmlIsLeftByteForByteIntact()
    {
        File.WriteAllText(m_File.Path, "<osm version='0.6'>\r\n  <way", new UTF8Encoding(true));
        byte[] saved = File.ReadAllBytes(m_File.Path);
        Assert.Null(m_File.TakeSavedEdit(Start));
        Assert.Throws<FormatException>(() => m_File.TakeSavedEdit(Start.AddSeconds(1)));
        Assert.Equal(saved, File.ReadAllBytes(m_File.Path));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(2)));
    }

    [Fact]
    public void SuccessfulReadbackUsesRealIdsAndRetainsUnrelatedTextAndCompleteRoutes()
    {
        const string untouched = "  <!-- keep   verbatim -->\r\n  <node id='99'  lon='1' lat='1' />";
        string draft = Initial.Replace("\n", "\r\n")
            .Replace("  <node id=\"99\" lat=\"1\" lon=\"1\" />", untouched)
            .Replace("</osm>", """
                <node id="-1" lat="0.01" lon="0.01" />
                <way id="-2"><nd ref="1"/><nd ref="-1"/><tag k="highway" v="residential"/></way>
                </osm>
                """.Replace("\n", "\r\n"));
        File.WriteAllText(m_File.Path, draft, new UTF8Encoding(true));
        Assert.Null(m_File.TakeSavedEdit(Start));
        var edit = m_File.TakeSavedEdit(Start.AddSeconds(1)).Value;
        const string before = """
            <osm version="0.6">
              <node id="1" lat="0" lon="0"><tag k="name" v="Old"/></node>
              <relation id="100">
                <member type="node" ref="1" role="platform"/>
                <tag k="type" v="route"/>
                <tag k="airimayor:required_bounds" v="0,0,100,100"/>
              </relation>
            </osm>
            """;
        const string observed = """
            <osm version="0.6">
              <node id="1" lat="0" lon="0"><tag k="name" v="Old"/></node>
              <node id="2" lat="0.01" lon="0.01"><tag k="airimayor:entity" v="1:4"/></node>
              <way id="30"><nd ref="1"/><nd ref="2"/><tag k="highway" v="residential"/><tag k="airimayor:entity" v="29:4"/></way>
            </osm>
            """;
        Assert.True(m_File.PublishApplied(edit.Draft, edit.Text, OsmDocument.Read(before), OsmDocument.Read(observed)));

        byte[] bytes = File.ReadAllBytes(m_File.Path);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        string written = File.ReadAllText(m_File.Path);
        Assert.Contains(untouched, written);
        Assert.DoesNotContain("airimayor:status", written);
        OsmDocument result = OsmDocument.Read(written);
        Assert.Equal(new long[] { 1, 2 }, result.Ways[30].NodeIds);
        Assert.Equal("29:4", result.Ways[30].Tags["airimayor:entity"]);
        Assert.False(result.Ways.ContainsKey(-2));
        Assert.False(result.Nodes.ContainsKey(-1));
        Assert.Equal(new long[] { 1, 99 }, result.Relations[100].Members.Select(member => member.Id));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(2)));
    }

    [Fact]
    public void DeletingTheFileDoesNotSubmitDemolitionOrRewriteIt()
    {
        File.Delete(m_File.Path);
        Assert.Null(m_File.TakeSavedEdit(Start));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(1)));
        Assert.False(File.Exists(m_File.Path));
    }

    public void Dispose()
    {
        File.Delete(m_File.Path);
        Directory.Delete(m_File.DirectoryPath);
        m_Temp.Delete();
    }
}
