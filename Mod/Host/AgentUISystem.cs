using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Text.Json.Nodes;
using airimayor.Agent;
using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using Game;
using Game.SceneFlow;
using Game.UI;
using UnityEngine.Scripting;

namespace airimayor.Host
{
    /// <summary>
    /// Bridges the agent loop to Gameface: publishes agent state and a live
    /// event stream (deltas, tool cards, status), and receives player commands
    /// (send / interrupt). Registered at UIUpdate so it keeps running while the
    /// simulation is paused.
    /// </summary>
    public sealed partial class AgentUISystem : UISystemBase
    {
        private const string Group = "airimayor";
        private const int MaxEventsPerUpdate = 32;

        private readonly ConcurrentQueue<(IAgentSession Owner, SessionUpdate Update)> m_Events =
            new ConcurrentQueue<(IAgentSession, SessionUpdate)>();
        private ValueBinding<string> m_StateBinding;
        private ValueBinding<string> m_PlacesBinding;
        private ValueBinding<string> m_PointModeBinding;
        private ValueBinding<string> m_PlaceNoticeBinding;
        private EventBinding<string> m_EventBinding;
        private int m_StateDirty;
        private IAgentSession m_Session;
        private Action<SessionUpdate> m_Receive;
        private SessionUpdate m_DeferredEvent;
        private int m_Reopen;
        private bool m_OpenWhenCityMapReady;

        private void OnHeadApplied()
        {
            Interlocked.Exchange(ref m_Reopen, 1);
        }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();

            m_StateBinding = new ValueBinding<string>(
                Group,
                "state",
                "{}",
                ValueWriters.Create<string>(),
                System.Collections.Generic.EqualityComparer<string>.Default);
            AddBinding(m_StateBinding);

            m_PlacesBinding = new ValueBinding<string>(
                Group,
                "places",
                "[]",
                ValueWriters.Create<string>(),
                System.Collections.Generic.EqualityComparer<string>.Default);
            AddBinding(m_PlacesBinding);
            m_PointModeBinding = new ValueBinding<string>(
                Group,
                "pointMode",
                "",
                ValueWriters.Create<string>(),
                System.Collections.Generic.EqualityComparer<string>.Default);
            AddBinding(m_PointModeBinding);
            m_PlaceNoticeBinding = new ValueBinding<string>(
                Group,
                "placeNotice",
                "",
                ValueWriters.Create<string>(),
                System.Collections.Generic.EqualityComparer<string>.Default);
            AddBinding(m_PlaceNoticeBinding);

            m_EventBinding = new EventBinding<string>(Group, "event", ValueWriters.Create<string>());
            AddBinding(m_EventBinding);

            AddBinding(new TriggerBinding<string>(
                Group,
                "send",
                OnSend,
                ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding(Group, "interrupt", OnInterrupt));
            AddBinding(new TriggerBinding<string>(
                Group,
                "pointMode",
                OnPointMode,
                ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(
                Group,
                "removePlace",
                OnRemovePlace,
                ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(
                Group,
                "framePlace",
                OnFramePlace,
                ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(
                Group,
                "openLink",
                OnOpenLink,
                ValueReaders.Create<string>()));

            BindConversations();
            Setting.HeadApplied += OnHeadApplied;
            PushState();
        }

        private static void OnOpenLink(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri address) &&
                (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
            {
                UnityEngine.Application.OpenURL(address.AbsoluteUri);
            }
        }

        [Preserve]
        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            LeaveGameSession();
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            if (mode != GameMode.Game)
            {
                LeaveGameSession();
                return;
            }

            m_OpenWhenCityMapReady = true;
            PushState();
        }

        private void LeaveGameSession()
        {
            m_OpenWhenCityMapReady = false;
            ClearPointedPlaces();
            CloseSession();
            ClearCity();
            ResetSessionState();
            PushState();
        }

        private static bool IsInLoadedCity()
        {
            GameManager manager = GameManager.instance;
            return manager != null &&
                   manager.gameMode == GameMode.Game &&
                   !manager.isGameLoading;
        }

        private void OnSend(string text)
        {
            if (!IsInLoadedCity() || m_Conversations == null || m_NeedsDecision) return;
            var places = PointedPlaces().TakeDraft();
            string words = text ?? "";
            if (string.IsNullOrWhiteSpace(words) && places.Count == 0) return;
            try
            {
                if (!PrepareToSend()) return;
                Interlocked.Exchange(ref m_Sending, 1);
                m_Session.Prompt(places.Count == 0 ? words : PointedPlaceText.Compose(words, places),
                    places.Count == 0 ? words : words.Trim(), places.Count == 0 ? null : PointedPlaceText.ToJson(places));
            }
            catch (Exception error) when (IsConversationError(error))
            {
                Interlocked.Exchange(ref m_Sending, 0);
                ReportConversationError(error.Message);
            }
        }

        private void OnPointMode(string mode)
        {
            if (!IsInLoadedCity())
            {
                return;
            }
            PointedPlaces().Begin(mode ?? "");
        }

        private void OnRemovePlace(string id)
        {
            if (!IsInLoadedCity())
            {
                return;
            }
            PointedPlaces().Remove(id);
        }

        private void OnFramePlace(string json)
        {
            if (!IsInLoadedCity() || !PointedPlaceText.TryParse(json, out PointedPlace place))
            {
                return;
            }
            PointedPlaces().Frame(place);
        }

        private CS2MCP.PointedPlaceToolSystem PointedPlaces()
        {
            return World.GetOrCreateSystemManaged<CS2MCP.PointedPlaceToolSystem>();
        }

        private void ClearPointedPlaces()
        {
            PointedPlaces().ClearDraft();
        }

        private void PublishPointedPlaces()
        {
            CS2MCP.PointedPlaceToolSystem places = PointedPlaces();
            string draft = places.DraftJson();
            if (m_PlacesBinding.value != draft)
            {
                m_PlacesBinding.Update(draft);
            }
            string mode = places.Mode ?? "";
            if (m_PointModeBinding.value != mode)
            {
                m_PointModeBinding.Update(mode);
            }
            string notice = places.Notice ?? "";
            if (m_PlaceNoticeBinding.value != notice)
            {
                m_PlaceNoticeBinding.Update(notice);
            }
        }

        private void OnInterrupt()
        {
            if (!IsInLoadedCity())
            {
                return;
            }
            m_Session?.Cancel();
        }

        private string CityName()
        {
            return World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>().cityName;
        }

        private void ResetSessionState()
        {
            while (m_Events.TryDequeue(out _)) { }
            m_DeferredEvent = null;
            Interlocked.Exchange(ref m_StateDirty, 1);
        }

        private void CloseSession()
        {
            Interlocked.Exchange(ref m_Sending, 0);
            m_Conversation?.Close();
            m_Conversation = null;
            IAgentSession session = m_Session;
            if (session == null) return;
            m_Session = null;
            session.Updated -= m_Receive;
            m_Receive = null;
            Mod.log.Info("agent session closed " + session.Record.SessionId);
            if (ReferenceEquals(AgentSessionHost.Current, session))
                AgentSessionHost.Current = null;
            AgentSessionHost.Closed = session is ClientSession builtIn ? builtIn.CloseAsync() : ((AcpSession)session).CloseAsync();
        }

        private void OnAgentEvent(IAgentSession owner, SessionUpdate agentEvent)
        {
            if (!ReferenceEquals(m_Session, owner) || agentEvent == null) return;
            if (agentEvent.Kind == "turn" || agentEvent.Kind == "error" ||
                agentEvent.Kind == "status" && agentEvent.Status == AgentStatus.Interrupted)
                Interlocked.Exchange(ref m_Sending, 0);
            m_Events.Enqueue((owner, agentEvent));
            if (NeedsStateSnapshot(agentEvent)) NotifyConversationChanged();
        }

        private static bool NeedsStateSnapshot(SessionUpdate agentEvent)
        {
            if (agentEvent.Kind == "user" ||
                agentEvent.Kind == "error" ||
                agentEvent.Kind == "turn" ||
                agentEvent.Kind == "tool" ||
                agentEvent.Kind == "city_receipt" ||
                agentEvent.Kind == "plan")
            {
                return true;
            }
            if (agentEvent.Kind != "status")
            {
                return false;
            }
            return agentEvent.Status == AgentStatus.Idle ||
                   agentEvent.Status == AgentStatus.Interrupted ||
                   agentEvent.Status == AgentStatus.Error;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            base.OnUpdate();
            if (Interlocked.Exchange(ref m_Reopen, 0) == 1 && m_Conversations != null && IsInLoadedCity())
                Select(m_Chat, AgentHead.Key(Setting.AppliedMayor));
            if (m_OpenWhenCityMapReady && CS2MCP.BridgeSystem.Instance?.CityMapDirectory != null && IsInLoadedCity())
            {
                m_OpenWhenCityMapReady = false;
                OpenCity();
            }
            OpenSelected();
            int processed = 0;
            while (processed < MaxEventsPerUpdate && TryDequeueForUi(out SessionUpdate agentEvent))
            {
                JsonObject update = JsonNode.Parse(agentEvent.ToJsonString()).AsObject();
                update["session"] = m_Session.Record.SessionId;
                m_EventBinding.Trigger(update.ToJsonString());
                processed++;
            }
            if (Interlocked.Exchange(ref m_StateDirty, 0) == 1)
            {
                PushState();
            }
            PublishPointedPlaces();
        }

        private bool TryDequeueForUi(out SessionUpdate agentEvent)
        {
            if (m_DeferredEvent != null)
            {
                agentEvent = m_DeferredEvent;
                m_DeferredEvent = null;
            }
            else if (!TryTakeCurrent(out agentEvent))
            {
                return false;
            }

            if (agentEvent.Kind != "delta")
            {
                return true;
            }

            var text = new StringBuilder(agentEvent.Text ?? "");
            while (TryTakeCurrent(out SessionUpdate next))
            {
                if (next.Kind != "delta")
                {
                    m_DeferredEvent = next;
                    break;
                }
                text.Append(next.Text ?? "");
            }

            agentEvent = new SessionUpdate
            {
                Kind = "delta",
                Text = text.ToString(),
            };
            return true;
        }

        private bool TryTakeCurrent(out SessionUpdate update)
        {
            while (m_Events.TryDequeue(out var entry))
            {
                if (ReferenceEquals(m_Session, entry.Owner))
                {
                    update = entry.Update;
                    return true;
                }
            }
            update = null;
            return false;
        }

        private void PushState()
        {
            string json = ConversationState().ToJsonString();
            if (m_StateBinding.value != json)
            {
                m_StateBinding.Update(json);
            }
        }

        [Preserve]
        protected override void OnDestroy()
        {
            Setting.HeadApplied -= OnHeadApplied;
            m_Saves.Capture = null;
            CloseSession();
            base.OnDestroy();
        }
    }
}
