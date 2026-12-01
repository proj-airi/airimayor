using System;
using System.IO;
using System.Text;
using airimayor.Host;
using Game;
using Game.SceneFlow;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class BridgeSystem
    {
        private RequestHandlers m_NativeCityFiles;
        private CityMapFile m_CityMapFile;
        private BridgeRequest m_CityFileRequest;
        private (OsmDocument Baseline, OsmDocument Draft, string Text)? m_PendingCityFile;
        private (OsmDocument Before, OsmDocument After)? m_ObservedCityFile;
        private DateTime m_NextCityFileOpen;
        private string m_CityFileReceipt;
        private bool m_CheckingCityFile;
        private bool m_CityFileChangedGame;

        internal string CityMapDirectory => m_CityMapFile?.Ready == true ? m_CityMapFile.DirectoryPath : null;

        internal OsmWay PublishedCityWay(long wayId) => m_CityMapFile?.PublishedWay(wayId);

        private void ResetCityMapFile(GameMode mode)
        {
            m_CityMapFile = mode == GameMode.Game
                ? new CityMapFile(Path.Combine(ModPaths.CityWorkspaceDirectory,
                    World.GetOrCreateSystemManaged<ConversationSaveSystem>().City.ToString("N"), CityLoadId.ToString("N")))
                : null;
            m_CityFileRequest = null;
            m_PendingCityFile = null;
            m_ObservedCityFile = null;
            m_CityFileReceipt = null;
            m_NextCityFileOpen = DateTime.MinValue;
        }

        private void UpdateCityMapFile()
        {
            if (m_CityMapFile == null || m_Clock == null || m_AsyncRequest != null)
                return;
            try
            {
                if (!m_CityMapFile.Ready)
                {
                    if (!AgentSessionHost.Closed.IsCompleted) return;
                    DateTime now = DateTime.UtcNow;
                    if (now < m_NextCityFileOpen) return;
                    m_NextCityFileOpen = now.AddSeconds(5);
                    OsmDocument city = m_NativeCityFiles.CaptureCityOsmFile();
                    if (city != null) m_CityMapFile.Publish(city);
                    return;
                }
                if (m_CityFileRequest != null)
                {
                    if (!m_CityFileRequest.CompletionTask.IsCompleted) return;
                    BridgeResponse response = m_CityFileRequest.CompletionTask.GetAwaiter().GetResult();
                    m_CityFileRequest = null;
                    FinishCityFileRequest(response);
                    return;
                }
                m_PendingCityFile = m_CityMapFile.TakeSavedEdit(DateTime.UtcNow);
                if (!m_PendingCityFile.HasValue) return;

                m_CityFileReceipt = Guid.NewGuid().ToString("N");
                ReportCityFile("pending", "Checking the saved changes to city.osm.");
                SubmitCityFile(preview: true, terrainRevision: null);
            }
            catch (Exception error) when (error is FormatException || error is IOException ||
                error is UnauthorizedAccessException || error is DecoderFallbackException || error is InvalidOperationException)
            {
                if (m_CityFileReceipt != null || error is FormatException || error is DecoderFallbackException ||
                    error is InvalidOperationException && m_CityMapFile.Ready)
                {
                    if (m_CityFileChangedGame)
                        FinishCityFile("partial", "Construction may have changed the city. The saved file could not be updated. " + error.Message);
                    else
                        FinishCityFile("rejected", error.Message);
                }
                else
                {
                    AgentTimeline.Warn(CityMapFile.Name, error.Message);
                }
            }
        }

        private void SubmitCityFile(bool preview, string terrainRevision)
        {
            var saved = m_PendingCityFile.Value;
            CityMapFile file = m_CityMapFile;
            var request = new BridgeRequest { Path = CityMapFile.Name, Applied = m_Clock };
            var submission = new CityOsmFileSubmission
            {
                CityLoadId = CityLoadId,
                Baseline = saved.Baseline,
                Draft = saved.Draft,
                Preview = preview,
                TerrainRevision = terrainRevision,
                IsCurrent = () => ReferenceEquals(file, m_CityMapFile) && IsCityMapActive() && file.Matches(saved.Text),
                Observe = (before, after, success) =>
                {
                    m_CityFileChangedGame = success || CityMapFile.Changed(before, after);
                    if (success) m_ObservedCityFile = (before, after);
                },
            };

            m_CheckingCityFile = preview;
            m_CityFileChangedGame = false;
            m_ObservedCityFile = null;
            BridgeResponse result = m_NativeCityFiles.SubmitCityOsmFile(request, submission);
            m_CityFileRequest = request;
            if (result != null)
                request.Complete(result);
            else
            {
                m_AsyncRequest = request;
                m_AsyncStartedUtc = DateTime.UtcNow;
            }
        }

        private static bool IsCityMapActive()
        {
            GameManager manager = GameManager.instance;
            return manager != null && manager.gameMode == GameMode.Game && !manager.isGameLoading;
        }

        private void FinishCityFileRequest(BridgeResponse response)
        {
            var saved = m_PendingCityFile.Value;
            var receipt = JObject.Parse(Encoding.UTF8.GetString(response.Body));
            if (m_CheckingCityFile && response.Success)
            {
                if (m_CityMapFile.Matches(saved.Text))
                    SubmitCityFile(preview: false, terrainRevision: (string)receipt["terrainRevision"]);
                else
                    FinishCityFile("rejected", "A newer save replaced this edit before construction.");
                return;
            }

            if (!response.Success)
            {
                string error = (string)receipt["error"] ?? "The game declined the saved changes.";
                if (!m_CheckingCityFile && (m_CityFileChangedGame || response.MayHaveChangedCity))
                {
                    m_CityMapFile.HoldAttempt(saved.Baseline, saved.Draft);
                    FinishCityFile("partial", error);
                }
                else FinishCityFile("rejected", error);
                return;
            }

            if ((bool?)receipt["noChanges"] == true)
            {
                FinishCityFile("applied", "There are no map changes to apply.");
                return;
            }

            m_CityMapFile.HoldAttempt(saved.Baseline, saved.Draft);
            if (m_ObservedCityFile is { } scope && m_CityMapFile.PublishApplied(saved.Draft, saved.Text, scope.Before, scope.After))
                FinishCityFile("applied", "Construction applied. city.osm now contains the geometry and IDs returned by the game.");
            else
                FinishCityFile("partial", "Construction applied. The saved city.osm was kept and needs review.");
        }

        private void FinishCityFile(string status, string text)
        {
            m_PendingCityFile = null;
            m_ObservedCityFile = null;
            m_CityFileChangedGame = false;
            ReportCityFile(status, text);
            m_CityFileReceipt = null;
        }

        private void ReportCityFile(string status, string text)
        {
            string receipt = m_CityFileReceipt ?? Guid.NewGuid().ToString("N");
            AgentSessionHost.Current?.CityFileReceipt(receipt, status, text);
            if (status == "rejected" || status == "partial")
                AgentTimeline.Warn(CityMapFile.Name, text);
            else if (status == "applied")
                AgentTimeline.Info(CityMapFile.Name, text);
        }
    }
}
