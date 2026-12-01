using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using airimayor.Agent;
using Colossal.UI.Binding;

namespace airimayor.Host
{
    public sealed partial class AgentUISystem
    {
        private ConversationSaveSystem m_Saves;
        private ConversationStore m_Conversations;
        private ConversationRun m_Conversation;
        private ChatProjection m_Archive;
        private string m_Draft = ConversationStore.NewId();
        private string m_Chat;
        private string m_SelectedCheckpoint;
        private string m_Mayor;
        private string m_Notice;
        private bool m_NeedsDecision;
        private bool m_SelectWhenClosed;
        private int m_Sending;
        private bool m_ContinuedFromLoad;

        private bool IsWorking => Volatile.Read(ref m_Sending) != 0 ||
            m_Session?.Status == AgentStatus.Thinking || m_Session?.Status == AgentStatus.Working;

        private void BindConversations()
        {
            m_Saves = World.GetOrCreateSystemManaged<ConversationSaveSystem>();
            m_Saves.Capture = CaptureConversation;
            AddBinding(new TriggerBinding<string>(Group, "conversation", OnConversationCommand, ValueReaders.Create<string>()));
        }

        private (string Chat, string Checkpoint) CaptureConversation()
        {
            var loaded = m_Saves.Loaded;
            if (m_Conversations == null ||
                ((m_SelectWhenClosed || m_NeedsDecision) && loaded?.Chat == m_Chat && !m_ContinuedFromLoad))
                return (loaded?.Chat, loaded?.Checkpoint);
            return (m_Chat, m_Conversation?.Head ?? m_SelectedCheckpoint);
        }

        private void OpenCity()
        {
            m_ContinuedFromLoad = false;
            m_Notice = null;
            try
            {
                m_Conversations = new ConversationStore(Path.Combine(ModPaths.RuntimeDataDirectory, "conversations"), m_Saves.City);
                var saved = m_Conversations.Find(m_Saves.Loaded?.Chat);
                Select(saved?.Id, saved?.Mayor);
                if (saved == null && m_Saves.Loaded?.Chat != null)
                    m_Notice = "The conversation saved with this city is unavailable.";
            }
            catch (Exception error) when (IsConversationError(error))
            {
                ReportConversationError(error.Message);
            }
        }

        private void ClearCity()
        {
            m_Conversations = null;
            m_Archive = null;
            m_Chat = m_Mayor = m_Notice = m_SelectedCheckpoint = null;
            m_NeedsDecision = m_SelectWhenClosed = false;
            m_ContinuedFromLoad = false;
        }

        private void Select(string chat, string mayor)
        {
            CloseSession();
            ResetSessionState();
            m_Archive = null;
            m_Draft = ConversationStore.NewId();
            m_Notice = null;
            m_Chat = chat;
            m_SelectedCheckpoint = m_Conversations?.Find(chat)?.Head;
            m_Mayor = mayor;
            m_NeedsDecision = false;
            m_SelectWhenClosed = true;
            OpenSelected();
            NotifyConversationChanged();
        }

        private void OpenSelected()
        {
            if (!m_SelectWhenClosed || !AgentSessionHost.Closed.IsCompleted || m_Conversations == null) return;
            string directory = CS2MCP.BridgeSystem.Instance?.CityMapDirectory;
            if (directory == null) return;
            m_SelectWhenClosed = false;
            try
            {
                CityConversation chat = m_Conversations.Find(m_Chat);
                m_Archive = null;
                if (chat == null) return;
                m_SelectedCheckpoint = chat.Head;
                m_NeedsDecision = chat.Head != null && m_Saves.Loaded?.Chat == chat.Id &&
                    m_Saves.Loaded.Checkpoint != chat.Head && !m_ContinuedFromLoad;
                MayorSelection selection = AgentHead.Resolve(m_Mayor ?? chat.Mayor);
                if (m_NeedsDecision || selection == null)
                {
                    m_Archive = m_Conversations.Archived(chat.Head);
                    m_Archive.SessionId = m_Draft;
                    if (selection == null)
                        m_Notice = "The saved mayor connection has changed. Choose a mayor to continue.";
                    return;
                }
                m_Conversation = m_Conversations.Open(chat.Id, AgentHead.Key(selection),
                    NotifyConversationChanged, ReportConversationError);
                var session = AgentHead.Open(CityName(), selection, directory, m_Conversation);
                m_Session = AgentSessionHost.Current = session;
                m_Receive = update => OnAgentEvent(session, update);
                session.Updated += m_Receive;
                Mod.log.Info("conversation opened " + chat.Id + " at " + (chat.Head ?? "start") + ", record " + session.Record.SessionId);
            }
            catch (Exception error) when (IsConversationError(error))
            {
                CloseSession();
                ReportConversationError(error.Message);
            }
            finally
            {
                PushState();
            }
        }

        private bool PrepareToSend()
        {
            if (m_Conversations == null || m_NeedsDecision || m_SelectWhenClosed) return false;
            if (m_Session != null) return m_Session.Status != AgentStatus.Error;
            if (m_Chat != null || !AgentSessionHost.Closed.IsCompleted) return false;
            MayorSelection selection = AgentHead.Resolve(m_Mayor) ?? Setting.AppliedMayor;
            CityConversation created = m_Conversations.Create(AgentHead.Key(selection));
            Select(created.Id, created.Mayor);
            return m_Session != null;
        }

        private void OnConversationCommand(string json)
        {
            if (!IsInLoadedCity() || m_Conversations == null) return;
            try
            {
                var command = JsonNode.Parse(json).AsObject();
                string action = (string)command["action"];
                string id = (string)command["id"];
                if (action == "rename")
                {
                    if (m_Conversations.Rename(id, (string)command["title"]) != 0)
                    {
                        if (id == m_Chat && m_Session is AcpSession external) _ = external.SyncTitleAsync(reportUnavailable: true);
                        NotifyConversationChanged();
                    }
                    return;
                }
                if (IsWorking || m_SelectWhenClosed) return;
                switch (action)
                {
                    case "new":
                        Select(null, null);
                        break;
                    case "open":
                        if (m_Conversations.Find(id) is CityConversation chat && (m_Chat != id || m_Session == null || m_Session.Status == AgentStatus.Error))
                            Select(chat.Id, chat.Mayor);
                        break;
                    case "mayor":
                        if (AgentHead.Resolve(id) != null && (id != m_Mayor || m_Session == null || m_Session.Status == AgentStatus.Error))
                            Select(m_Chat, id);
                        break;
                    case "continue":
                        if (m_NeedsDecision)
                        {
                            m_ContinuedFromLoad = true;
                            m_NeedsDecision = false;
                            m_SelectWhenClosed = true;
                            OpenSelected();
                            NotifyConversationChanged();
                        }
                        break;
                    case "fork":
                        if (m_NeedsDecision && m_Saves.Loaded?.Chat == m_Chat &&
                            m_Conversations.Fork(m_Chat, m_Saves.Loaded.Checkpoint) is CityConversation fork)
                        {
                            Select(fork.Id, fork.Mayor);
                        }
                        break;
                }
            }
            catch (Exception error) when (IsConversationError(error))
            {
                ReportConversationError(error.Message);
            }
        }

        private JsonObject ConversationState()
        {
            JsonObject state = m_Session != null ? JsonNode.Parse(m_Session.ChatStateJson()).AsObject()
                : m_Archive != null ? JsonNode.Parse(m_Archive.Json(0)).AsObject()
                : new JsonObject { ["session"] = m_Draft, ["messages"] = new JsonArray(), ["status"] = "Idle" };
            if (m_Conversations == null)
            {
                state["notice"] = m_Notice;
                return state;
            }
            var chats = m_Conversations.List();
            CityConversation active = m_Conversations.Find(m_Chat);
            string mayor = m_Mayor ?? active?.Mayor ?? AgentHead.Key(Setting.AppliedMayor);
            var choices = AgentHead.Choices()
                .Where(selection => selection.Source != AgentHead.External || !string.IsNullOrWhiteSpace(selection.ExternalAgent))
                .Select(AgentHead.Key)
                .Concat(active?.Mayors.Keys.Where(key => key.StartsWith("acp:", StringComparison.Ordinal)) ?? Enumerable.Empty<string>())
                .Distinct();
            state["conversation"] = new JsonObject
            {
                ["id"] = active?.Id,
                ["title"] = active?.Title ?? active?.Preview,
                ["mayor"] = mayor,
                ["mayors"] = new JsonArray(choices.Select(key => (JsonNode)JsonValue.Create(key)).ToArray()),
                ["save"] = m_Saves.Loaded?.Name,
                ["ready"] = !m_SelectWhenClosed && !m_NeedsDecision &&
                    (m_Session != null ? m_Session.Status != AgentStatus.Error : m_Chat == null),
                ["decision"] = m_NeedsDecision,
                ["canFork"] = m_NeedsDecision && m_Saves.Loaded?.Chat == m_Chat && m_Conversations.CanFork(m_Chat, m_Saves.Loaded.Checkpoint),
                ["chats"] = new JsonArray(chats.Select(chat => new JsonObject
                {
                    ["id"] = chat.Id, ["title"] = chat.Title, ["mayor"] = chat.Mayor
                }).ToArray())
            };
            state["notice"] = m_Notice;
            if (IsWorking) state["busy"] = true;
            return state;
        }

        private void NotifyConversationChanged() => Interlocked.Exchange(ref m_StateDirty, 1);

        private void ReportConversationError(string message)
        {
            m_Notice = SessionRecord.RedactSecrets(message);
            Mod.log.Warn(m_Notice);
            NotifyConversationChanged();
        }

        private static bool IsConversationError(Exception error) =>
            error is IOException || error is UnauthorizedAccessException || error is JsonException || error is InvalidOperationException;
    }
}
