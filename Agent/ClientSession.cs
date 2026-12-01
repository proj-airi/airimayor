using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace airimayor.Agent
{
    /// <summary>The built-in chat adapter. Harness owns model history, tools, plans and background tasks.</summary>
    public sealed class ClientSession : IAgentSession
    {
        private readonly SemaphoreSlim m_Gate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource m_Lifetime = new CancellationTokenSource();
        private readonly Channel<bool> m_Wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
        });
        private readonly List<ChatMessage> m_CurrentInput = new List<ChatMessage>();
        private readonly ChatProjection m_View;
        private readonly CityFunctions m_Functions;
        private readonly HarnessTrace m_Trace;
        private readonly Func<Task> m_Open;
        private readonly Task m_Loop;
        private readonly ConversationRun m_Conversation;
        private readonly Func<string, IChatClient> m_OpenClient;
        private IChatClient m_Client;
        private Task m_Ready;
        private CancellationTokenSource m_RunCancellation;
        private Task m_Active;
        private AIAgent m_Agent;
        private Microsoft.Agents.AI.AgentSession m_Session;
        private InMemoryChatHistoryProvider m_History;
        private MessageInjectingChatClient m_Injection;

        public SessionRecord Record { get; }
        public AgentStatus Status => m_View.Status;
        public event Action<SessionUpdate> Updated
        {
            add { m_View.Updated += value; }
            remove { m_View.Updated -= value; }
        }

        public ClientSession(Func<string, IChatClient> openClient, IAgentTools tools, string instructions,
            int windowTokens, int outputTokens, bool vision, SessionRecordOptions recordOptions, Action<string> warn = null,
            string cityMapDirectory = null)
            : this(openClient, tools, instructions, windowTokens, outputTokens, vision, recordOptions, warn, cityMapDirectory, null)
        {
        }

        internal ClientSession(Func<string, IChatClient> openClient, IAgentTools tools, string instructions,
            int windowTokens, int outputTokens, bool vision, SessionRecordOptions recordOptions, Action<string> warn,
            string cityMapDirectory, ConversationRun conversation)
        {
            m_Conversation = conversation;
            m_OpenClient = openClient;
            Record = new SessionRecord(Guid.NewGuid().ToString("N"), recordOptions, warn);
            Record.DeclareGap("Output not delivered by the model and records interrupted by storage failure are unavailable");
            Record.DeclareGap("Model records use SDK semantic content; raw transport payloads and provider-private fields are unavailable");
            m_Trace = new HarnessTrace(Record);
            m_View = conversation?.View ?? new ChatProjection();
            m_View.SessionId = Record.SessionId;
            m_Functions = new CityFunctions(tools, Record, m_View.Apply);
            m_Open = async () =>
            {
                m_Client = m_Trace.Observe(openClient(conversation?.Backend.Route ?? Record.SessionId));
                var logger = new HostDiagnostics(Record, warn);
                var fileStore = cityMapDirectory == null ? null : new FileSystemAgentFileStore(cityMapDirectory);
                var child = CreateAgent("inspector", vision, instructions, windowTokens, outputTokens, logger, null, fileStore, out _);
                m_Agent = CreateAgent("mayor", vision, instructions, windowTokens, outputTokens, logger, new[] { child }, fileStore, out m_History);
                await OpenHistoryAsync().ConfigureAwait(false);
                m_Injection = m_Agent.GetService<MessageInjectingChatClient>();
            };
            m_Loop = Task.Run(LoopAsync);
        }

        private async Task OpenHistoryAsync()
        {
            if (m_Conversation?.Native is JsonNode saved)
            {
                using (var state = JsonDocument.Parse(saved.ToJsonString()))
                    m_Session = await m_Agent.DeserializeSessionAsync(state.RootElement, cancellationToken: m_Lifetime.Token).ConfigureAwait(false);
            }
            else m_Session = await m_Agent.CreateSessionAsync(m_Lifetime.Token).ConfigureAwait(false);

            if (m_Conversation == null) return;
            m_Session.StateBag.TryRemoveValue("MessageInjectingChatClient.PendingInjectedMessages");
            var history = m_History.GetMessages(m_Session).ToList();
            foreach (FunctionResultContent result in history.SelectMany(message => message.Contents).OfType<FunctionResultContent>())
            {
                if (result.Result is JsonElement array && array.ValueKind == JsonValueKind.Array && array.GetArrayLength() > 0
                    && array.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("$type", out _)))
                    result.Result = array.Deserialize<AIContent[]>(AIJsonUtilities.DefaultOptions);
            }
            history.AddRange(ConversationTransfer.Messages(m_Conversation.Transfer));
            m_History.SetMessages(m_Session, history);
            string plan = SessionPlan.Format((await m_Agent.GetService<TodoProvider>().GetAllTodosAsync(m_Session).ConfigureAwait(false))
                .Select(todo => (todo.Title, "medium", todo.IsComplete ? "completed" : "pending")));
            if (m_Conversation.Native != null && m_Conversation.Transfer.Length == 0)
                m_View.Apply(new SessionUpdate { Kind = "plan", Text = plan });
        }

        private AIAgent CreateAgent(string name, bool vision, string instructions, int window, int outputTokens,
            ILoggerFactory logger, IEnumerable<AIAgent> children, AgentFileStore fileStore, out InMemoryChatHistoryProvider history)
        {
            var summarizer = m_Client.AsBuilder()
                .Use((messages, options, next, cancellationToken) => next(
                    messages.Append(new ChatMessage(ChatRole.User, "Summarize the preceding conversation according to the system instructions. Do not continue the conversation.")),
                    options, cancellationToken))
                .ConfigureOptions(options => options.MaxOutputTokens = Math.Min(outputTokens, 4096))
                .UseOpenTelemetry(sourceName: HarnessTrace.SourceName, configure: telemetry => telemetry.EnableSensitiveData = true)
                .Build();
            var compaction = new RecordedCompaction(summarizer, window, outputTokens, Record);
            history = new InMemoryChatHistoryProvider(new InMemoryChatHistoryProviderOptions { ChatReducer = compaction.AsChatReducer() });
            var agent = new HarnessAgent(m_Client, new HarnessAgentOptions
            {
                Name = name,
                HarnessInstructions = "",
                DisableWebSearch = true,
                DisableFileMemory = true,
                FileAccessStore = fileStore,
                FileAccessProviderOptions = fileStore == null ? null : new FileAccessProviderOptions
                {
                    DisableReadOnlyToolApproval = true,
                    DisableWriteToolApproval = true,
                },
                DisableAgentSkillsProvider = true,
                DisableAgentModeProvider = true,
                DisableToolAutoApproval = true,
                DisableApprovalResponseBinding = true,
                DisableApprovalNotRequiredFunctionBypassing = true,
                DisableOpenTelemetry = false,
                OpenTelemetrySourceName = HarnessTrace.SourceName,
                ChatHistoryProvider = history,
                // Harness reloads this reduced history before every model call, including tool-loop iterations.
                DisableCompaction = true,
                MaxContextWindowTokens = window,
                MaxOutputTokens = outputTokens,
                MaximumIterationsPerRequest = int.MaxValue,
                ChatOptions = new ChatOptions { Instructions = instructions, Tools = m_Functions.List(vision), MaxOutputTokens = outputTokens },
                BackgroundAgents = children,
            }, logger);
            return m_Trace.Observe(CancelledRunRecovery.Wrap(agent, history, Record));
        }

        public void Prompt(string text) => Prompt(text, text, null);

        public void Prompt(string modelText, string displayText, string placesJson)
        {
            if (m_Lifetime.IsCancellationRequested) throw new ObjectDisposedException(nameof(ClientSession));
            var input = new ChatMessage(ChatRole.User, modelText) { MessageId = Guid.NewGuid().ToString("N") };
            Record.Record("input.received", new JsonObject
            {
                ["messageId"] = input.MessageId, ["origin"] = "player", ["text"] = modelText, ["displayText"] = displayText ?? modelText,
                ["places"] = string.IsNullOrEmpty(placesJson) ? null : JsonNode.Parse(placesJson),
            });
            m_View.Apply(new SessionUpdate { Kind = "user", Text = displayText ?? modelText, Places = placesJson });
            Observe(AcceptAsync(input, "player"));
        }

        public void CityFileReceipt(string receiptId, string status, string text)
        {
            if (m_Lifetime.IsCancellationRequested) return;
            var receipt = new CityFileReceiptMessage(receiptId, status, text);
            Record.Record("city.file.receipt", receipt.TraceData());
            m_View.Apply(receipt.ToUpdate());
            if (!receipt.IsTerminal) return;

            var input = new ChatMessage(ChatRole.System, receipt.ModelText) { MessageId = receiptId };
            Record.Record("input.received", new JsonObject
            {
                ["messageId"] = input.MessageId, ["origin"] = CityFileReceiptMessage.Kind, ["text"] = input.Text,
            });
            Observe(AcceptAsync(input, CityFileReceiptMessage.Kind));
        }

        private async Task AcceptAsync(ChatMessage input, string origin)
        {
            await m_Gate.WaitAsync(m_Lifetime.Token).ConfigureAwait(false);
            try
            {
                if (m_Ready == null) m_Ready = m_Open();
                await m_Ready.ConfigureAwait(false);
                Record.Record("input.queued", new JsonObject { ["messageId"] = input.MessageId, ["origin"] = origin });
                try { await m_Injection.EnqueueMessagesAsync(m_Session, new[] { input }, m_Lifetime.Token).ConfigureAwait(false); }
                catch (Exception error)
                {
                    Record.Record("input.queue.failed", new JsonObject { ["messageId"] = input.MessageId, ["exception"] = SessionRecord.ExceptionData(error) });
                    throw;
                }
                if (m_Active != null && !m_Active.IsCompleted && !m_RunCancellation.IsCancellationRequested)
                    m_CurrentInput.Add(input);
                else
                    m_Wake.Writer.TryWrite(true);
            }
            finally { m_Gate.Release(); }
        }

        public void Cancel()
        {
            string request = Guid.NewGuid().ToString("N");
            Record.Record("stop.requested", new JsonObject { ["requestId"] = request, ["reason"] = "player" });
            Observe(CancelAsync(request));
        }

        private async Task CancelAsync(string request)
        {
            await m_Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                while (m_Wake.Reader.TryRead(out _)) { }
                var pendingIds = m_Session == null ? Array.Empty<string>() :
                    (await m_Injection.GetPendingMessagesAsync(m_Session).ConfigureAwait(false)).Select(message => message.MessageId).ToArray();
                Record.Record("stop.applied", new JsonObject
                {
                    ["requestId"] = request, ["reason"] = "player", ["active"] = m_Active != null && !m_Active.IsCompleted,
                    ["messageIds"] = JsonSerializer.SerializeToNode(m_CurrentInput.Select(message => message.MessageId)),
                    ["pendingMessageIds"] = JsonSerializer.SerializeToNode(pendingIds),
                });
                m_RunCancellation?.Cancel();
                if (m_Active == null)
                    m_View.Apply(new SessionUpdate { Kind = "status", Status = AgentStatus.Interrupted });
            }
            finally { m_Gate.Release(); }
        }

        public string ChatStateJson() => m_View.Json(m_Wake.Reader.Count);

        private async Task LoopAsync()
        {
            try
            {
                while (await m_Wake.Reader.WaitToReadAsync(m_Lifetime.Token).ConfigureAwait(false))
                {
                    await m_Gate.WaitAsync(m_Lifetime.Token).ConfigureAwait(false);
                    try
                    {
                        if (!m_Wake.Reader.TryRead(out _)) continue;
                        var input = await m_Injection.GetPendingMessagesAsync(m_Session, m_Lifetime.Token).ConfigureAwait(false);
                        if (input.Count == 0) continue;
                        m_CurrentInput.Clear();
                        m_CurrentInput.AddRange(input);
                        m_RunCancellation = CancellationTokenSource.CreateLinkedTokenSource(m_Lifetime.Token);
                        m_Active = RunAsync(input, m_RunCancellation.Token);
                    }
                    finally { m_Gate.Release(); }
                    await m_Active.ConfigureAwait(false);
                    await m_Gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        // A prompt can arrive after the SDK's final queue check. Stop leaves it for the next player prompt.
                        if (!m_RunCancellation.IsCancellationRequested &&
                            (await m_Injection.GetPendingMessagesAsync(m_Session).ConfigureAwait(false)).Count > 0)
                            m_Wake.Writer.TryWrite(true);
                        m_Active = null;
                        m_RunCancellation.Dispose();
                        m_RunCancellation = null;
                        m_CurrentInput.Clear();
                    }
                    finally { m_Gate.Release(); }
                }
            }
            catch (OperationCanceledException) when (m_Lifetime.IsCancellationRequested) { }
            finally
            {
                try
                {
                    if (m_Session != null)
                        await m_Agent.GetService<BackgroundAgentsProvider>().ReleaseSessionAsync(m_Session).ConfigureAwait(false);
                }
                finally
                {
                    m_Client?.Dispose();
                    m_Trace.Dispose();
                    Record.Dispose();
                }
            }
        }

        private async Task RunAsync(IReadOnlyList<ChatMessage> input, CancellationToken cancellationToken)
        {
            string[] playerText = input.Where(item => item.Role == ChatRole.User).Select(item => item.Text).ToArray();
            Record.TurnStart(Guid.NewGuid().ToString("N"), playerText.Length == 0 ? null : string.Join("\n", playerText));
            m_View.Apply(new SessionUpdate { Kind = "status", Status = AgentStatus.Thinking });
            var calls = new Dictionary<string, FunctionCallContent>();
            string stopReason = "completed";
            Exception failure = null;
            try
            {
                await foreach (var update in m_Agent.RunStreamingAsync(Array.Empty<ChatMessage>(), m_Session, cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    foreach (var content in update.Contents)
                    {
                        if (content is TextContent text)
                            m_View.Apply(new SessionUpdate { Kind = "delta", Text = text.Text });
                        else if (content is FunctionCallContent call)
                        {
                            calls[call.CallId] = call;
                            if (!m_Functions.Contains(call.Name))
                                m_View.Apply(new SessionUpdate
                                {
                                    Kind = "tool", CallId = m_Functions.Id(m_Session, call.CallId), Tool = call.Name,
                                    Text = JsonSerializer.Serialize(call.Arguments), Status = AgentStatus.Working,
                                });
                        }
                        else if (content is FunctionResultContent result && calls.TryGetValue(result.CallId, out var original)
                            && !m_Functions.Contains(original.Name))
                        {
                            m_View.Apply(new SessionUpdate
                            {
                                Kind = "tool", CallId = m_Functions.Id(m_Session, result.CallId), Tool = original.Name,
                                Text = JsonSerializer.Serialize(original.Arguments), Result = ResultText(result.Result),
                                Status = result.Exception == null ? AgentStatus.Idle : AgentStatus.Error,
                            });
                        }
                    }
                }
            }
            catch (Exception error)
            {
                bool cancelled = cancellationToken.IsCancellationRequested;
                stopReason = cancelled ? "cancelled" : "failed";
                failure = error;
                await PreserveInputsAsync(error, stopReason).ConfigureAwait(false);
                if (cancelled)
                    m_View.Apply(new SessionUpdate { Kind = "status", Status = AgentStatus.Interrupted });
                else
                    ReportError("agent", error);
            }
            finally
            {
                var todos = await m_Agent.GetService<TodoProvider>().GetAllTodosAsync(m_Session).ConfigureAwait(false);
                m_View.Apply(new SessionUpdate
                {
                    Kind = "plan", Text = SessionPlan.Format(todos.Select(todo =>
                        (todo.Title, "medium", todo.IsComplete ? "completed" : "pending"))),
                });
                Record.TurnFinish(new JsonObject { ["stopReason"] = stopReason, ["exception"] = SessionRecord.ExceptionData(failure) });
                if (m_Conversation != null && !m_Lifetime.IsCancellationRequested && stopReason != "failed")
                    await CheckpointAsync(stopReason == "completed").ConfigureAwait(false);
                m_View.Apply(new SessionUpdate { Kind = "status", Status = AgentStatus.Idle });
                m_View.Apply(new SessionUpdate { Kind = "turn" });
            }
        }

        private async Task CheckpointAsync(bool completed)
        {
            try
            {
                JsonElement state = await m_Agent.SerializeSessionAsync(m_Session).ConfigureAwait(false);
                var native = JsonNode.Parse(state.GetRawText()).AsObject();
                (native["stateBag"] as JsonObject)?.Remove("MessageInjectingChatClient.PendingInjectedMessages");
                m_Conversation.Commit(native);
                if (completed) _ = NameConversationAsync();
            }
            catch (Exception error)
            {
                ReportError("conversation", error);
            }
        }

        private async Task NameConversationAsync()
        {
            try
            {
                var input = m_Conversation.StartNaming();
                if (input.Text == null) return;
                using (IChatClient client = m_OpenClient(ConversationStore.NewId()))
                {
                    ChatResponse response = await client.GetResponseAsync(
                        new[] { new ChatMessage(ChatRole.User, input.Text) },
                        new ChatOptions { Instructions = "Give this conversation a short title in the player's language. Return only the title.", MaxOutputTokens = 256 },
                        m_Lifetime.Token).ConfigureAwait(false);
                    m_Conversation.CompleteNaming(input.Revision, response.Text);
                }
            }
            catch (Exception error)
            {
                if (!m_Lifetime.IsCancellationRequested)
                    Record.Log("conversation.title", error.Message, "warning", error);
            }
        }

        private async Task PreserveInputsAsync(Exception error, string reason)
        {
            await m_Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var history = m_History.GetMessages(m_Session).ToList();
                JsonObject before = Record.KeepMessages(history);
                var pending = await m_Injection.GetPendingMessagesAsync(m_Session).ConfigureAwait(false);
                var restored = new List<string>();
                foreach (var input in m_CurrentInput)
                    if (!history.Any(item => item.MessageId == input.MessageId) && !pending.Any(item => item.MessageId == input.MessageId))
                    {
                        history.Add(input);
                        restored.Add(input.MessageId);
                    }
                m_History.SetMessages(m_Session, history);
                Record.Record("history.repaired", new JsonObject
                {
                    ["path"] = m_CurrentInput.Any(message => message.Role == ChatRole.User) ? "player-input" : "city-receipt",
                    ["reason"] = reason,
                    ["before"] = before, ["after"] = Record.KeepMessages(history),
                    ["pendingMessageIds"] = JsonSerializer.SerializeToNode(pending.Where(message => message.MessageId != null).Select(message => message.MessageId)),
                    ["restoredMessageIds"] = JsonSerializer.SerializeToNode(restored), ["restoredToolCallIds"] = new JsonArray(),
                    ["exception"] = SessionRecord.ExceptionData(error),
                });
            }
            finally { m_Gate.Release(); }
        }

        private static string ResultText(object result) => result is IEnumerable<AIContent> content
            ? string.Join("\n", content.OfType<TextContent>().Select(item => item.Text))
            : result as string ?? JsonSerializer.Serialize(result);

        private void ReportError(string source, Exception error)
        {
            string text = SessionRecord.RedactSecrets(error.Message);
            Record.Log(source, text, "error", error);
            m_View.Apply(new SessionUpdate { Kind = "error", Text = text });
        }

        private async void Observe(Task task)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) when (m_Lifetime.IsCancellationRequested) { }
            catch (Exception error) { ReportError("client", error); }
        }

        public void Dispose() => m_Lifetime.Cancel();
        public async Task CloseAsync()
        {
            Dispose();
            await m_Loop.ConfigureAwait(false);
        }
    }
}
