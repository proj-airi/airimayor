using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using airimayor.Agent;

namespace airimayor.Host
{
    internal sealed class MayorSelection
    {
        public readonly string Source;
        public readonly string ExternalAgent;
        public readonly ProviderConnection Connection;
        public readonly ResolvedModelConnection Model;
        public readonly string ConnectionError;

        public MayorSelection(string source, string externalAgent, ProviderConnection connection, ModelCatalogSnapshot catalog)
        {
            if (source != AgentHead.BuiltIn && source != AgentHead.External)
                throw new InvalidOperationException("Unknown mayor source.");
            Source = source;
            ExternalAgent = externalAgent;
            Connection = connection;
            if (source == AgentHead.BuiltIn)
            {
                try { Model = catalog.Resolve(connection); }
                catch (InvalidOperationException e) { ConnectionError = e.Message; }
            }
        }
    }

    /// <summary>
    /// Opens the chat session. The city and the settings check both use this.
    /// </summary>
    internal static class AgentHead
    {
        internal const string BuiltIn = "built-in";
        internal const string External = "external";
        internal static readonly AcpRegistry Registry = new AcpRegistry(Path.Combine(ModPaths.RuntimeDataDirectory, "acp"));
        internal static readonly ModelCatalog Catalog = new ModelCatalog(Path.Combine(ModPaths.RuntimeDataDirectory, "models-dev-v2.json"));

        internal static string Key(MayorSelection selection)
        {
            if (selection.Source == External) return "acp:" + selection.ExternalAgent;
            bool vision = Setting.StaticVisionTools && (selection.Model?.Images ?? true);
            var tools = new Cs2AgentTools().List(vision);
            string[] shape = new[] { selection.Connection.ProviderId, selection.Connection.Model,
                selection.Model?.Route.Endpoint, selection.Model?.Route.Protocol.ToString(),
                selection.Connection.WindowTokens.ToString(), selection.Model?.WindowTokens.ToString(), selection.Model?.OutputTokens.ToString(), AgentSystemPrompt.Text }
                .Concat(tools.Select(tool => tool.Name + "\n" + tool.Description + "\n" + tool.ParametersJson)).ToArray();
            using (var hash = SHA256.Create())
                return BuiltIn + ":" + Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\0", shape))));
        }

        internal static MayorSelection Resolve(string key)
        {
            MayorSelection selected = Setting.AppliedMayor;
            if (key == null || key == Key(selected)) return selected;
            if (key.StartsWith("acp:", StringComparison.Ordinal))
                return new MayorSelection(External, key.Substring(4), selected.Connection, Catalog.Current);
            var builtIn = new MayorSelection(BuiltIn, selected.ExternalAgent, selected.Connection, Catalog.Current);
            return key == Key(builtIn) ? builtIn : null;
        }

        internal static MayorSelection[] Choices()
        {
            MayorSelection selected = Setting.AppliedMayor;
            string other = selected.Source == BuiltIn ? External : BuiltIn;
            return new[] { selected, new MayorSelection(other, selected.ExternalAgent, selected.Connection, Catalog.Current) };
        }

        internal static IAgentSession Open(string city, MayorSelection selection = null, string cityMapDirectory = null,
            ConversationRun conversation = null)
        {
            selection = selection ?? Setting.AppliedMayor;
            var tools = new Cs2AgentTools();
            if (selection.Source == External)
            {
                if (string.IsNullOrEmpty(selection.ExternalAgent))
                    throw new InvalidOperationException("Choose an external agent, then apply settings.");
                string root = Mod.InstallDirectory;
                string mcp = string.IsNullOrEmpty(root)
                    ? null
                    : Path.Combine(root, "mcp", "airimayor-mcp.exe");
                return new AcpSession(
                    tools,
                    AgentSystemPrompt.Text,
                    () => Setting.StaticVisionTools,
                    Registry,
                    selection.ExternalAgent,
                    mcp,
                    cityMapDirectory ?? ModPaths.CityWorkspaceDirectory,
                    Record(selection, city),
                    message => Mod.log.Warn(message), conversation);
            }
            ResolvedModelConnection model = selection.Model;
            return new ClientSession(id =>
            {
                if (selection.ConnectionError != null) throw new InvalidOperationException(selection.ConnectionError);
                return ModelProviders.CreateChatClient(model, id, localHistory: conversation != null);
            }, tools, AgentSystemPrompt.Text,
                model?.WindowTokens ?? 128_000, model?.OutputTokens ?? 16_384, Setting.StaticVisionTools && (model?.Images ?? true),
                Record(selection, city), message => Mod.log.Warn(message), cityMapDirectory, conversation);
        }

        private static SessionRecordOptions Record(MayorSelection selection, string city)
        {
            return new SessionRecordOptions
            {
                Root = ModPaths.SessionsDirectory,
                Clock = () => CS2MCP.BridgeSystem.Instance?.Clock,
                Facts = new JsonObject
                {
                    ["head"] = selection.Source == BuiltIn ? BuiltIn : selection.ExternalAgent,
                    ["modVersion"] = typeof(Mod).Assembly.GetName().Version.ToString(),
                    ["city"] = city,
                    ["provider"] = selection.Source == BuiltIn ? selection.Connection.ProviderId : null,
                    ["model"] = selection.Source == BuiltIn ? selection.Connection.Model : null,
                    ["protocol"] = selection.Source == BuiltIn ? selection.Model?.Route.Protocol.ToString() ?? "unconfigured" : "ACP",
                },
            };
        }
    }
}
