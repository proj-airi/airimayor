using CS2MCP;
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
        </osm>
        """;
    private readonly DirectoryInfo m_Temp = Directory.CreateTempSubdirectory();
    private readonly CityMapFile m_File;

    public CityMapFileTests()
    {
        m_File = new CityMapFile(Path.Combine(m_Temp.FullName, "city"));
        m_File.Publish(OsmDocument.Read(Initial), "Ready");
    }

    [Fact]
    public void ReadsOnlySettledSavedChangesAndPostsStatusInTheSameFile()
    {
        File.WriteAllText(m_File.Path, Initial.Replace("Old", "New"));
        Assert.Null(m_File.TakeSavedEdit(Start));
        var edit = Assert.IsType<(OsmDocument Baseline, OsmDocument Draft, string Text)>(
            m_File.TakeSavedEdit(Start.AddSeconds(1)));
        Assert.Equal("Old", edit.Baseline.Nodes[1].Tags["name"]);
        Assert.Equal("New", edit.Draft.Nodes[1].Tags["name"]);
        Assert.True(m_File.Matches(edit.Text));
        Assert.Contains("Checking saved changes", File.ReadAllText(m_File.Path));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(2)));
        Assert.Single(Directory.GetFiles(m_File.DirectoryPath));
    }

    [Fact]
    public void PreservesNewerTextAndRejectsFormattingOnlyReplaysOfAPartialEdit()
    {
        File.WriteAllText(m_File.Path, Initial.Replace("Old", "New"));
        m_File.TakeSavedEdit(Start);
        var edit = m_File.TakeSavedEdit(Start.AddSeconds(1)).Value;
        m_File.HoldAttempt(edit.Baseline, edit.Draft);

        string newer = Initial.Replace("Old", "New") + "\n";
        File.WriteAllText(m_File.Path, newer);
        Assert.False(m_File.Publish(OsmDocument.Read(Initial), "Applied", edit.Text));
        m_File.Reject(edit.Draft, edit.Text, "stale");
        Assert.Equal(newer, File.ReadAllText(m_File.Path));

        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(2)));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(3)));
        string retained = File.ReadAllText(m_File.Path);
        Assert.Contains("An earlier edit changed the city", retained);
        Assert.Equal("New", OsmDocument.Read(retained).Nodes[1].Tags["name"]);
    }

    [Fact]
    public void RestoresAnAccidentallyDeletedMapWithoutSubmittingDemolition()
    {
        File.Delete(m_File.Path);
        Assert.Null(m_File.TakeSavedEdit(Start));
        Assert.Null(m_File.TakeSavedEdit(Start.AddSeconds(1)));
        Assert.Equal("Old", OsmDocument.Read(File.ReadAllText(m_File.Path)).Nodes[1].Tags["name"]);
    }

    public void Dispose()
    {
        File.Delete(m_File.Path);
        Directory.Delete(m_File.DirectoryPath);
        m_Temp.Delete();
    }
}
