using CS2MCP;
using System.Text;
using Unity.Mathematics;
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
    private const string NativeProfile = """
        <osm version="0.6">
          <node id="1" lat="0" lon="0"><tag k="airimayor:facility" v="9:2"/></node>
          <node id="2" lat="0" lon="0"><tag k="public_transport" v="platform"/><tag k="airimayor:station" v="10"/></node>
          <node id="3" lat="0" lon="0.0001"><tag k="public_transport" v="platform"/><tag k="airimayor:station" v="10"/></node>
          <node id="4" lat="0" lon="0.0002"><tag k="airimayor:waypoint" v="yes"/></node>
          <node id="5" lat="0.0001" lon="0"/><node id="6" lat="0.0001" lon="0.0001"/>
          <node id="7" lat="0.0002" lon="0"/><node id="8" lat="0.0002" lon="0.0001"/>
          <node id="9" lat="0.0002" lon="0.0002"/><node id="10" lat="0.0002" lon="0.0003"/>
          <node id="11" lat="0.0003" lon="0.0002"/><node id="12" lat="0.0003" lon="0.0003"/>
          <way id="10"><nd ref="5"/><nd ref="6"/><nd ref="8"/><nd ref="7"/><nd ref="5"/>
            <tag k="building" v="yes"/><tag k="airimayor:entity" v="9:2"/>
          </way>
          <way id="20"><nd ref="9"/><nd ref="10"/><nd ref="12"/><nd ref="11"/><nd ref="9"/>
            <tag k="airimayor:operational_area" v="storage"/>
          </way>
          <relation id="20">
            <member type="node" ref="1" role="owner"/>
            <member type="way" ref="20" role="perimeter"/>
            <tag k="type" v="site"/><tag k="site" v="operational_area"/>
          </relation>
          <relation id="30">
            <member type="node" ref="2" role="platform"/>
            <member type="node" ref="4" role="via"/>
            <member type="node" ref="3" role="platform"/>
            <tag k="type" v="route"/><tag k="route" v="tram"/>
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
        Assert.DoesNotContain("airimayor:entity", written);
        Assert.Equal("29:4", m_File.PublishedWay(30).Tags["airimayor:entity"]);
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

    [Fact]
    public void SuccessfulReadbackRemovesCompletedDeleteActions()
    {
        const string untouched = "<node id='1' lat='0' lon='0'><tag k='name' v='Old'/></node>";
        string saved = $"<osm version='0.6'>{untouched}<node id='99' action='delete'/><relation id='100' action='delete'/></osm>";
        File.WriteAllText(m_File.Path, saved);
        Assert.Null(m_File.TakeSavedEdit(Start));
        var edit = m_File.TakeSavedEdit(Start.AddSeconds(1)).Value;
        Assert.True(m_File.PublishApplied(edit.Draft, edit.Text, edit.Baseline, edit.Draft));
        Assert.Equal($"<osm version='0.6'>{untouched}</osm>", File.ReadAllText(m_File.Path));
    }

    [Fact]
    public void PublishesStandardStationAndSiteReferencesAndRestoresPrivateIdentityOnSave()
    {
        OsmDocument native = OsmDocument.Read(NativeProfile);
        OsmDocument map = OsmDocument.Read(CityOsmProfile.Publish(native).Write());
        Assert.DoesNotContain(1L, map.Nodes.Keys);
        Assert.DoesNotContain(4L, map.Nodes.Keys);
        Assert.Empty(map.Elements.SelectMany(element => element.Tags.Keys).Intersect(new[]
            { "airimayor:entity", "airimayor:facility", "airimayor:station", "airimayor:waypoint" }));
        Assert.Equal(new OsmMember(OsmKind.Way, 10, "owner"), map.Relations[20].Members[0]);
        Assert.Equal(new long[] { 2, 3 }, map.Relations[30].Members.Select(member => member.Id));
        Assert.Equal("station", map.Ways[10].Tags["public_transport"]);
        OsmRelation area = Assert.Single(map.Relations.Values, relation => CityOsm.Tag(relation, "public_transport") == "stop_area");
        Assert.Equal(new[] { new OsmMember(OsmKind.Way, 10, ""), new OsmMember(OsmKind.Node, 2, "platform"), new OsmMember(OsmKind.Node, 3, "platform") }, area.Members);

        OsmDocument compiled = CityOsmProfile.Compile(native, map);
        Assert.True(new CityOsmFileEdit(native, compiled, new float4(-100, -100, 100, 100)).IsEmpty);
    }

    [Fact]
    public void RejectsEditsToDerivedStationAndSiteOwnership()
    {
        OsmDocument native = OsmDocument.Read(NativeProfile);
        OsmDocument map = CityOsmProfile.Publish(native);
        OsmRelation area = Assert.Single(map.Relations.Values, relation => CityOsm.Tag(relation, "public_transport") == "stop_area");
        area.Members.RemoveAt(1);
        FormatException changedArea = Assert.Throws<FormatException>(() => CityOsmProfile.Compile(native, map));
        Assert.Contains($"relation {area.Id}", changedArea.Message);

        map = CityOsmProfile.Publish(native);
        map.Relations[20].Members[0] = new OsmMember(OsmKind.Way, 20, "owner");
        FormatException changedOwner = Assert.Throws<FormatException>(() => CityOsmProfile.Compile(native, map));
        Assert.Contains("relation 20", changedOwner.Message);
    }

    [Fact]
    public void HidesExactCapturedCurveAndAcceptsAnAuthoredCurve()
    {
        const string initial = """
            <osm version="0.6">
              <node id="1" lat="0" lon="0"/>
              <node id="2" lat="0" lon="0.0001"/>
              <way id="3"><nd ref="1"/><nd ref="2"/><tag k="highway" v="residential"/>
                <tag k="airimayor:curve" v="0,0,0,3,0,0,7,0,0,11,0,0"/>
                <tag k="airimayor:ends" v="0,0,0,11,0,0"/>
              </way>
            </osm>
            """;
        OsmDocument native = OsmDocument.Read(initial);
        OsmDocument map = CityOsmProfile.Publish(native);
        Assert.DoesNotContain(CityOsm.CurveTag, map.Ways[3].Tags.Keys);
        Assert.True(native.Ways[3].SameContent(CityOsmProfile.Compile(native, map).Ways[3]));
        map.Ways[3].Tags[CityOsm.CurveTag] = "0,0,0,3,0,1,7,0,1,11,0,0";
        Assert.Equal(map.Ways[3].Tags[CityOsm.CurveTag], CityOsmProfile.Compile(native, map).Ways[3].Tags[CityOsm.CurveTag]);
    }

    public void Dispose()
    {
        File.Delete(m_File.Path);
        Directory.Delete(m_File.DirectoryPath);
        m_Temp.Delete();
    }
}
