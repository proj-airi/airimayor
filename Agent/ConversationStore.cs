using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace airimayor.Agent
{
    internal sealed class CityConversation
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Preview { get; set; }
        public string FirstInput { get; set; }
        public long TitleRevision { get; set; }
        public string PendingTitleMayor { get; set; }
        public bool NameRequested { get; set; }
        public DateTime Used { get; set; }
        public string Head { get; set; }
        public string Mayor { get; set; }
        public Dictionary<string, ConversationMayor> Mayors { get; set; } = new Dictionary<string, ConversationMayor>();
    }

    internal sealed class ConversationMayor
    {
        public string Route { get; set; } = ConversationStore.NewId();
        public string Through { get; set; }
        public string PendingTransfer { get; set; }
        public string AcpSession { get; set; }
        public string ForkCursor { get; set; }
        public Dictionary<string, string> Cursors { get; set; } = new Dictionary<string, string>();
    }

    internal sealed class ConversationCheckpoint
    {
        public string Id { get; set; }
        public string Parent { get; set; }
        public string Mayor { get; set; }
        public string AcpAnchor { get; set; }
        public bool HasNative { get; set; }
        public SessionUpdate[] Updates { get; set; }
    }

    internal sealed class ConversationStore
    {
        private sealed class Catalog
        {
            public int Version { get; set; }
            public Dictionary<string, CityConversation> Chats { get; set; }
        }

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { IncludeFields = true };
        private readonly string m_Directory;
        private readonly string m_Index;
        private readonly Catalog m_Catalog;
        private readonly Dictionary<string, ConversationCheckpoint> m_Checkpoints = new Dictionary<string, ConversationCheckpoint>();
        private readonly object m_Gate = new object();

        internal ConversationStore(string root, Guid city)
        {
            m_Directory = Path.Combine(root, "v1", city.ToString("N"));
            m_Index = Path.Combine(m_Directory, "chats.json");
            m_Catalog = File.Exists(m_Index) ? JsonSerializer.Deserialize<Catalog>(File.ReadAllText(m_Index), Json)
                : new Catalog { Version = 1, Chats = new Dictionary<string, CityConversation>() };
            if (m_Catalog?.Version != 1 || m_Catalog.Chats == null)
                throw new InvalidDataException("This city's conversations use an unsupported format.");
        }

        internal static string NewId() => Guid.NewGuid().ToString("N");

        internal (string Id, string Title, string Mayor)[] List()
        {
            lock (m_Gate)
                return m_Catalog.Chats.Values.OrderByDescending(chat => chat.Used)
                    .Select(chat => (chat.Id, chat.Title ?? chat.Preview, chat.Mayor)).ToArray();
        }

        internal CityConversation Find(string id)
        {
            lock (m_Gate)
                return id != null && m_Catalog.Chats.TryGetValue(id, out var chat) ? Copy(chat) : null;
        }

        internal CityConversation Create(string mayor)
        {
            var chat = new CityConversation { Id = NewId(), Mayor = mayor, Used = DateTime.UtcNow };
            chat.Mayors.Add(mayor, new ConversationMayor());
            lock (m_Gate)
                Publish(chat);
            return chat;
        }

        internal ConversationRun Open(string id, string mayor, Action changed, Action<string> warn)
        {
            lock (m_Gate)
            {
                CityConversation chat = Copy(m_Catalog.Chats[id]);
                if (!chat.Mayors.TryGetValue(mayor, out var backend))
                    chat.Mayors.Add(mayor, backend = new ConversationMayor());
                var history = History(chat.Head);
                int alreadyReceived = backend.Through == null ? -1 : history.FindIndex(item => item.Id == backend.Through);
                int pending = backend.PendingTransfer == null ? -1 : history.FindIndex(item => item.Id == backend.PendingTransfer);
                if ((backend.Through != null && alreadyReceived < 0) || (backend.PendingTransfer != null && pending < 0))
                    throw new InvalidDataException("The mayor's conversation position is unavailable.");
                var view = Project(history);
                int transferAfter = Math.Max(alreadyReceived, pending);
                var transfer = transferAfter == history.Count - 1 ? Array.Empty<SessionUpdate>()
                    : Project(history.Skip(transferAfter + 1)).Dialogue();
                JsonNode native = alreadyReceived >= 0 && history[alreadyReceived].HasNative
                    ? JsonNode.Parse(File.ReadAllText(PositionPath(backend.Through, "native"))) : null;
                chat.Mayor = mayor;
                chat.Used = DateTime.UtcNow;
                Publish(chat);
                return new ConversationRun(this, id, mayor, chat.Head, backend, view, transfer,
                    native, changed, warn);
            }
        }

        internal ChatProjection Archived(string head)
        {
            lock (m_Gate)
                return Project(History(head));
        }

        internal bool CanFork(string chatId, string checkpointId)
        {
            lock (m_Gate)
                return ForkPoint(chatId, checkpointId, out _, out _);
        }

        internal CityConversation Fork(string chatId, string checkpointId)
        {
            lock (m_Gate)
            {
                if (!ForkPoint(chatId, checkpointId, out var checkpoint, out string cursor))
                    return null;
                CityConversation source = m_Catalog.Chats[chatId];
                var fork = new CityConversation
                {
                    Id = NewId(), Title = source.Title, TitleRevision = source.TitleRevision, Preview = source.Preview,
                    FirstInput = source.FirstInput, Head = checkpoint.Id, Mayor = checkpoint.Mayor, Used = DateTime.UtcNow
                };
                var backend = new ConversationMayor { Through = checkpoint.Id, ForkCursor = cursor };
                if (cursor != null)
                    backend.AcpSession = source.Mayors[checkpoint.Mayor].AcpSession;
                fork.Mayors.Add(fork.Mayor, backend);
                Publish(fork);
                return fork;
            }
        }

        private bool ForkPoint(string id, string point, out ConversationCheckpoint checkpoint, out string cursor)
        {
            checkpoint = null;
            cursor = null;
            if (point == null || id == null || !m_Catalog.Chats.TryGetValue(id, out var chat))
                return false;
            checkpoint = History(chat.Head).Find(item => item.Id == point);
            if (checkpoint == null || !chat.Mayors.TryGetValue(checkpoint.Mayor, out var mayor))
                return false;
            return mayor.AcpSession == null ? checkpoint.HasNative : mayor.Cursors.TryGetValue(point, out cursor);
        }

        internal string Commit(string id, string mayor, SessionUpdate[] updates, JsonNode state, string anchor)
        {
            lock (m_Gate)
            {
                CityConversation chat = Copy(m_Catalog.Chats[id]);
                var checkpoint = new ConversationCheckpoint
                {
                    Id = NewId(), Parent = chat.Head, Mayor = mayor, HasNative = state != null,
                    AcpAnchor = anchor, Updates = updates
                };
                if (state != null) WriteAtomic(PositionPath(checkpoint.Id, "native"), state);
                WriteAtomic(PositionPath(checkpoint.Id, "checkpoints"), checkpoint);
                chat.Head = checkpoint.Id;
                chat.Mayors[mayor].Through = checkpoint.Id;
                chat.Mayors[mayor].PendingTransfer = null;
                chat.Used = DateTime.UtcNow;
                if (chat.FirstInput == null)
                {
                    var first = updates.FirstOrDefault(update => update.Kind == "user");
                    if (first != null)
                    {
                        string words = first.Text?.Trim();
                        if (string.IsNullOrEmpty(words) && first.Places != null)
                            words = (string)JsonNode.Parse(first.Places)?.AsArray().FirstOrDefault()?["name"];
                        chat.FirstInput = words;
                        string preview = OneLine(words);
                        chat.Preview = preview != null && preview.Length > 80 ? preview.Substring(0, 79) + "…" : preview;
                    }
                }
                Publish(chat);
                m_Checkpoints.Add(checkpoint.Id, checkpoint);
                return checkpoint.Id;
            }
        }

        internal void AttachAcp(string id, string mayor, string session)
        {
            lock (m_Gate)
            {
                CityConversation chat = Copy(m_Catalog.Chats[id]);
                chat.Mayors[mayor].AcpSession = session;
                chat.Mayors[mayor].ForkCursor = null;
                Publish(chat);
            }
        }

        internal void BeginTransfer(string id, string mayor, string head)
        {
            lock (m_Gate)
            {
                CityConversation chat = Copy(m_Catalog.Chats[id]);
                chat.Mayors[mayor].PendingTransfer = head;
                Publish(chat);
            }
        }

        internal bool NoteCursor(string id, string mayor, string cursor, string anchor, bool canFork)
        {
            lock (m_Gate)
            {
                CityConversation chat = Copy(m_Catalog.Chats[id]);
                var backend = chat.Mayors[mayor];
                string existing = backend.Cursors.FirstOrDefault(pair => pair.Value == cursor).Key;
                if (!canFork)
                {
                    if (existing == null) return false;
                    backend.Cursors.Remove(existing);
                }
                else
                {
                    if (existing != null || anchor == null) return false;
                    string point = History(backend.Through).LastOrDefault(item => item.Mayor == mayor && item.AcpAnchor == anchor)?.Id;
                    if (point == null) return false;
                    backend.Cursors[point] = cursor;
                }
                Publish(chat);
                return true;
            }
        }

        internal long Rename(string id, string title)
        {
            lock (m_Gate)
            {
                string name = OneLine(title);
                if (name == null || id == null || !m_Catalog.Chats.TryGetValue(id, out var current))
                    return 0;
                CityConversation chat = Copy(current);
                chat.Title = name;
                chat.PendingTitleMayor = chat.Mayor.StartsWith("acp:", StringComparison.Ordinal) ? chat.Mayor : null;
                chat.TitleRevision++;
                Publish(chat);
                return chat.TitleRevision;
            }
        }

        internal bool AgentTitle(string id, string title, bool replay)
        {
            lock (m_Gate)
            {
                CityConversation current = m_Catalog.Chats[id];
                string name = OneLine(title);
                if ((replay && current.TitleRevision != 0) || (name == current.Title && current.PendingTitleMayor == null))
                    return false;
                CityConversation chat = Copy(current);
                chat.Title = name;
                chat.TitleRevision++;
                chat.PendingTitleMayor = null;
                Publish(chat);
                return true;
            }
        }

        internal (string Text, long Revision) PendingTitle(string id, string mayor)
        {
            lock (m_Gate)
            {
                CityConversation chat = m_Catalog.Chats[id];
                return chat.PendingTitleMayor == mayor ? (chat.Title, chat.TitleRevision) : default;
            }
        }

        internal bool ConfirmTitle(string id, string mayor, long version, string title)
        {
            lock (m_Gate)
            {
                CityConversation current = m_Catalog.Chats[id];
                if (current.TitleRevision != version || current.PendingTitleMayor != mayor)
                    return false;
                CityConversation chat = Copy(current);
                chat.Title = OneLine(title) ?? chat.Title;
                chat.PendingTitleMayor = null;
                Publish(chat);
                return true;
            }
        }

        internal (string Text, long Revision) StartNaming(string id, string mayor)
        {
            lock (m_Gate)
            {
                CityConversation current = m_Catalog.Chats[id];
                if (current.Mayor != mayor || current.Title != null || current.NameRequested || current.FirstInput == null)
                    return default;
                CityConversation chat = Copy(current);
                chat.NameRequested = true;
                Publish(chat);
                return (chat.FirstInput, chat.TitleRevision);
            }
        }

        internal bool CompleteNaming(string id, string mayor, long version, string title)
        {
            lock (m_Gate)
            {
                CityConversation current = m_Catalog.Chats[id];
                if (current.Mayor != mayor || current.TitleRevision != version || OneLine(title) == null)
                    return false;
                CityConversation chat = Copy(current);
                chat.Title = OneLine(title);
                chat.TitleRevision++;
                Publish(chat);
                return true;
            }
        }

        private static ChatProjection Project(IEnumerable<ConversationCheckpoint> history)
        {
            var view = new ChatProjection();
            foreach (ConversationCheckpoint checkpoint in history)
                foreach (SessionUpdate update in checkpoint.Updates)
                    view.Apply(update);
            view.FinishRestoring();
            return view;
        }

        private List<ConversationCheckpoint> History(string head)
        {
            var history = new List<ConversationCheckpoint>();
            var seen = new HashSet<string>();
            while (head != null)
            {
                if (!seen.Add(head)) throw new InvalidDataException("The conversation history has a cycle.");
                ConversationCheckpoint checkpoint = Read(head);
                history.Add(checkpoint);
                head = checkpoint.Parent;
            }
            history.Reverse();
            return history;
        }

        private ConversationCheckpoint Read(string id)
        {
            if (m_Checkpoints.TryGetValue(id, out var checkpoint)) return checkpoint;
            checkpoint = JsonSerializer.Deserialize<ConversationCheckpoint>(File.ReadAllText(PositionPath(id, "checkpoints")), Json);
            if (checkpoint == null || checkpoint.Id != id || checkpoint.Updates == null)
                throw new InvalidDataException("The conversation checkpoint is invalid.");
            m_Checkpoints[id] = checkpoint;
            return checkpoint;
        }

        private string PositionPath(string id, string directory)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("The conversation checkpoint ID is invalid.");
            return Path.Combine(m_Directory, directory, id + ".json");
        }

        private void Publish(CityConversation chat)
        {
            var next = new Catalog { Version = m_Catalog.Version, Chats = new Dictionary<string, CityConversation>(m_Catalog.Chats) { [chat.Id] = chat } };
            WriteAtomic(m_Index, next);
            m_Catalog.Chats = next.Chats;
        }

        private static CityConversation Copy(CityConversation chat) =>
            JsonSerializer.Deserialize<CityConversation>(JsonSerializer.SerializeToUtf8Bytes(chat, Json), Json);

        private static void WriteAtomic<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + NewId() + ".tmp";
            try
            {
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private static string OneLine(string text) => string.IsNullOrWhiteSpace(text) ? null
            : string.Join(" ", text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
    }

    internal sealed class ConversationRun
    {
        private readonly ConversationStore m_Store;
        private readonly Action m_Changed;
        private readonly Action<string> m_Warn;
        private readonly object m_Gate = new object();
        private readonly List<SessionUpdate> m_Updates = new List<SessionUpdate>();
        private string m_Head;
        private bool m_Closed;
        internal string Chat { get; }
        internal string Mayor { get; }
        internal string Head => Volatile.Read(ref m_Head);
        internal ChatProjection View { get; }
        internal ConversationMayor Backend { get; }
        internal SessionUpdate[] Transfer { get; }
        internal JsonNode Native { get; }

        internal ConversationRun(ConversationStore store, string chat, string mayor, string head,
            ConversationMayor backend, ChatProjection view, SessionUpdate[] transfer, JsonNode native, Action changed, Action<string> warn)
        {
            m_Store = store;
            Chat = chat;
            Mayor = mayor;
            m_Head = head;
            Backend = backend;
            View = view;
            Transfer = transfer;
            Native = native;
            m_Changed = changed;
            m_Warn = warn;
            View.Updated += Observe;
        }

        private void Observe(SessionUpdate update)
        {
            if (update.Kind == "status" || update.Kind == "turn") return;
            lock (m_Gate)
            {
                if (m_Closed) return;
                if (update.Kind == "delta" && m_Updates.LastOrDefault()?.Kind == "delta")
                    m_Updates[m_Updates.Count - 1] = new SessionUpdate { Kind = "delta", Text = m_Updates[m_Updates.Count - 1].Text + update.Text };
                else m_Updates.Add(update);
            }
        }

        internal void Commit(JsonNode native, string anchor = null)
        {
            lock (m_Gate)
            {
                if (m_Closed) return;
                m_Updates.Add(new SessionUpdate { Kind = "turn" });
                string committed = m_Store.Commit(Chat, Mayor, m_Updates.ToArray(), native, anchor);
                Volatile.Write(ref m_Head, committed);
                m_Updates.Clear();
            }
            m_Changed();
        }

        internal void AttachAcp(string id)
        {
            lock (m_Gate)
            {
                if (m_Closed) return;
                m_Store.AttachAcp(Chat, Mayor, id);
            }
            m_Changed();
        }

        internal void BeginTransfer()
        {
            lock (m_Gate)
            {
                if (m_Closed) throw new OperationCanceledException();
                m_Store.BeginTransfer(Chat, Mayor, Head);
            }
        }

        internal void Cursor(string cursor, string anchor, bool support) => Update(() => m_Store.NoteCursor(Chat, Mayor, cursor, anchor, support));
        internal void Warn(string message) => m_Warn(message);
        internal void Title(string title, bool replay) => Update(() => m_Store.AgentTitle(Chat, title, replay));
        internal (string Text, long Revision) PendingTitle() => m_Store.PendingTitle(Chat, Mayor);
        internal void ConfirmTitle(long revision, string title) => Update(() => m_Store.ConfirmTitle(Chat, Mayor, revision, title));
        internal (string Text, long Revision) StartNaming() => m_Store.StartNaming(Chat, Mayor);
        internal void CompleteNaming(long revision, string title) => Update(() => m_Store.CompleteNaming(Chat, Mayor, revision, title));

        internal void Close()
        {
            lock (m_Gate) m_Closed = true;
            View.Updated -= Observe;
        }

        private void Update(Func<bool> action)
        {
            try
            {
                lock (m_Gate)
                {
                    if (m_Closed || !action()) return;
                }
                m_Changed();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                m_Warn(error.Message);
            }
        }
    }
}
