using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace airimayor.Agent
{
    /// <summary>
    /// The chat's session: prompt, cancel, and the update stream.
    /// Implemented by the built-in and external mayor sessions.
    /// </summary>
    public interface IAgentSession : IDisposable
    {
        event Action<SessionUpdate> Updated;

        /// <summary>This session's record. City code writes its notes here while the session is live.</summary>
        SessionRecord Record { get; }
        AgentStatus Status { get; }

        void Prompt(string text);

        void Prompt(string modelText, string displayText, string placesJson);

        void CityFileReceipt(string receiptId, string status, string text);

        void Cancel();

        string ChatStateJson();
    }

    public readonly struct CityFileReceiptMessage
    {
        public const string Kind = "city_receipt";

        public CityFileReceiptMessage(string id, string status, string text)
        {
            Id = id;
            Status = status;
            Text = SessionRecord.Truncate(SessionRecord.RedactSecrets(text ?? ""), 1000);
        }

        public string Id { get; }
        public string Status { get; }
        public string Text { get; }
        public bool IsTerminal => Status != "pending";

        public string ModelText =>
            "The game reports the saved city.osm edit as " + Status + ". Game detail: " +
            JsonSerializer.Serialize(Text) +
            ". Use this result to continue the player's request. Reply only with relevant progress or a next action.";

        public SessionUpdate ToUpdate() => new SessionUpdate
        {
            Kind = Kind,
            CallId = Id,
            Text = Text,
            Status = Status switch
            {
                "pending" => AgentStatus.Working,
                "applied" => AgentStatus.Idle,
                "partial" => AgentStatus.Interrupted,
                _ => AgentStatus.Error,
            },
        };

        public JsonObject TraceData() =>
            new JsonObject { ["receiptId"] = Id, ["status"] = Status, ["text"] = Text };
    }
}
