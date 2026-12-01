using System.Text.Json.Nodes;
using airimayor.Agent;
using Xunit;

namespace airimayor.Tests
{
    public sealed class ConversationStoreTests : IDisposable
    {
        private readonly string m_Root = Directory.CreateTempSubdirectory("airimayor-conversations-").FullName;
        private readonly Guid m_City = Guid.NewGuid();
        private const string BuiltIn = "built-in:test";
        private const string External = "acp:sample";

        private ConversationStore Store() => new ConversationStore(m_Root, m_City);

        [Fact]
        public void Save_points_reopen_and_branch_from_their_exact_position()
        {
            ConversationStore store = Store();
            CityConversation chat = store.Create(BuiltIn);
            ConversationRun run = Open(store, chat.Id, BuiltIn);
            string route = run.Backend.Route;
            AddTurn(run, "Reserve the riverbank", "The bank is clear.", new JsonObject { ["summary"] = "Keep the bank clear" });
            string savePoint = run.Head;
            AddTurn(run, "Build a bus stop", "The stop is ready.", new JsonObject { ["summary"] = "Add the stop" });
            string latest = run.Head;
            run.Close();

            store = Store();
            run = Open(store, chat.Id, BuiltIn);
            Assert.Equal(latest, run.Head);
            Assert.Equal(route, run.Backend.Route);
            Assert.Equal("Add the stop", (string)run.Native["summary"]);
            Assert.Empty(run.Transfer);
            Assert.Equal(new[] { "Reserve the riverbank", "The bank is clear.", "Build a bus stop", "The stop is ready." }, Dialogue(run));
            Assert.Empty(new ConversationStore(m_Root, Guid.NewGuid()).List());

            CityConversation fork = store.Fork(chat.Id, savePoint);
            Assert.NotEqual(chat.Id, fork.Id);
            ConversationRun branch = Open(store, fork.Id, BuiltIn);
            Assert.Equal(savePoint, branch.Head);
            Assert.NotEqual(route, branch.Backend.Route);
            Assert.Equal("Keep the bank clear", (string)branch.Native["summary"]);
            Assert.Equal(new[] { "Reserve the riverbank", "The bank is clear." }, Dialogue(branch));
            AddTurn(branch, "Grow the park", "The park is ready.", new JsonObject());
            Assert.Equal(latest, Store().Find(chat.Id).Head);
            Assert.NotEqual(savePoint, Store().Find(fork.Id).Head);
        }

        [Fact]
        public void Returning_mayors_receive_only_new_dialogue_and_keep_their_own_state()
        {
            ConversationStore store = Store();
            CityConversation chat = store.Create(External);
            ConversationRun external = Open(store, chat.Id, External);
            external.AttachAcp("original");
            AddTurn(external, "Lay out the station", "The station faces south.");
            external.Close();

            ConversationRun builtIn = Open(store, chat.Id, BuiltIn);
            Assert.Equal(new[] { "Lay out the station", "The station faces south." }, builtIn.Transfer.Select(update => update.Text));
            Assert.Null(builtIn.Native);
            AddTurn(builtIn, "Add a plaza", "The plaza is west of the station.", new JsonObject());
            builtIn.Close();

            store = Store();
            external = Open(store, chat.Id, External);
            Assert.Equal("original", external.Backend.AcpSession);
            Assert.Equal(new[] { "Add a plaza", "The plaza is west of the station." }, external.Transfer.Select(update => update.Text));
            external.BeginTransfer();
            external.Close();

            external = Open(Store(), chat.Id, External);
            Assert.Equal("original", external.Backend.AcpSession);
            Assert.Equal(external.Head, external.Backend.PendingTransfer);
            Assert.Empty(external.Transfer);
            AddTurn(external, "Keep the station", "The station will stay.");
            Assert.Null(Store().Find(chat.Id).Mayors[External].PendingTransfer);
        }

        [Fact]
        public void Live_titles_win_over_replay_and_old_rename_acknowledgments()
        {
            ConversationStore store = Store();
            CityConversation chat = store.Create(External);
            ConversationRun external = Open(store, chat.Id, External);
            external.Title("Initial agent title", replay: true);
            long rename = store.Rename(chat.Id, "  West   plaza ");
            Assert.Equal(("West plaza", rename), external.PendingTitle());
            external.Title("Initial agent title", replay: true);
            Assert.Equal("West plaza", store.Find(chat.Id).Title);
            Assert.Null(Open(store, chat.Id, BuiltIn).PendingTitle().Text);

            external.Title("Agent's latest title", replay: false);
            external.ConfirmTitle(rename, "West plaza!");
            Assert.Equal("Agent's latest title", Store().Find(chat.Id).Title);
            external.Title(null, replay: false);
            Assert.Null(Store().Find(chat.Id).Title);
        }

        [Fact]
        public void External_forks_require_a_cursor_at_the_requested_position()
        {
            ConversationStore store = Store();
            CityConversation chat = store.Create(External);
            ConversationRun external = Open(store, chat.Id, External);
            external.AttachAcp("original");
            AddTurn(external, "Make room for the station", "Done.", anchor: "agent_message:first");
            string savePoint = external.Head;
            AddTurn(external, "Build a plaza", "Plaza built.", anchor: "agent_message:second");
            external.Cursor("later", "agent_message:second", true);
            Assert.False(store.CanFork(chat.Id, savePoint));

            external.Cursor("exact", "agent_message:first", true);
            Assert.True(store.CanFork(chat.Id, savePoint));
            CityConversation fork = Store().Fork(chat.Id, savePoint);
            ConversationRun branch = Open(Store(), fork.Id, External);
            Assert.Equal("original", branch.Backend.AcpSession);
            Assert.Equal("exact", branch.Backend.ForkCursor);
            Assert.Equal(new[] { "Make room for the station", "Done." }, Dialogue(branch));

            branch.AttachAcp("forked");
            Assert.Equal("forked", Store().Find(fork.Id).Mayors[External].AcpSession);
            Assert.Equal("original", Store().Find(chat.Id).Mayors[External].AcpSession);
        }

        private static ConversationRun Open(ConversationStore store, string id, string mayor) =>
            store.Open(id, mayor, () => { }, message => Assert.Fail(message));

        private static void AddTurn(ConversationRun run, string user, string answer, JsonNode native = null, string anchor = null)
        {
            run.View.Apply(new SessionUpdate { Kind = "user", Text = user });
            run.View.Apply(new SessionUpdate { Kind = "delta", Text = answer });
            run.Commit(native, anchor);
            run.View.Apply(new SessionUpdate { Kind = "turn" });
        }

        private static string[] Dialogue(ConversationRun run) => run.View.Dialogue().Select(update => update.Text).ToArray();

        public void Dispose() => Directory.Delete(m_Root, recursive: true);
    }
}
