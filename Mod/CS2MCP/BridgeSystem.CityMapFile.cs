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
        private DateTime m_NextCityFileOpen;
        private bool m_CheckingCityFile;
        private bool m_CityFileChangedGame;

        internal string CityMapDirectory => m_CityMapFile?.Ready == true ? m_CityMapFile.DirectoryPath : null;

        private void ResetCityMapFile(GameMode mode)
        {
            m_CityMapFile = mode == GameMode.Game
                ? new CityMapFile(Path.Combine(ModPaths.CityWorkspaceDirectory, CityLoadId.ToString("N")))
                : null;
            m_CityFileRequest = null;
            m_PendingCityFile = null;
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
                    DateTime now = DateTime.UtcNow;
                    if (now < m_NextCityFileOpen) return;
                    m_NextCityFileOpen = now.AddSeconds(5);
                    OsmDocument city = m_NativeCityFiles.CaptureCityOsmFile();
                    if (city != null)
                        m_CityMapFile.Publish(city, "Ready. Save changes to this file to apply them in the game.");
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
                if (m_PendingCityFile.HasValue)
                    SubmitCityFile(preview: true, terrainRevision: null);
            }
            catch (Exception error) when (error is FormatException || error is IOException ||
                error is UnauthorizedAccessException || error is DecoderFallbackException)
            {
                m_PendingCityFile = null;
                AgentTimeline.Warn(CityMapFile.Name, error.Message);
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
                Observe = (before, after, success) => m_CityFileChangedGame = success || CityMapFile.Changed(before, after),
            };

            m_CheckingCityFile = preview;
            m_CityFileChangedGame = false;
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
                    m_PendingCityFile = null;
                return;
            }

            m_PendingCityFile = null;
            string error = (string)receipt["error"];
            if (response.Success)
            {
                m_CityMapFile.HoldAttempt(saved.Baseline, saved.Draft);
                OsmDocument observed = m_NativeCityFiles.CaptureCityOsmFile();
                if (observed != null && m_CityMapFile.Publish(observed, "Saved changes applied in the game.", saved.Text))
                {
                    AgentTimeline.Info(CityMapFile.Name, "Saved changes applied in the game.");
                    return;
                }
                AgentTimeline.Warn(CityMapFile.Name, "The edit applied. The current file was preserved for review.");
                return;
            }

            if (!m_CheckingCityFile && (m_CityFileChangedGame || response.MayHaveChangedCity))
                m_CityMapFile.HoldAttempt(saved.Baseline, saved.Draft);

            string message = error ?? "The game declined the saved changes.";
            m_CityMapFile.Reject(saved.Draft, saved.Text, message);
            AgentTimeline.Warn(CityMapFile.Name, message);
        }
    }
}
