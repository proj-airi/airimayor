using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using dotacp.protocol;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;

namespace airimayor.Host
{
    internal sealed class AcpConnection : IDisposable
    {
        private readonly JsonRpc m_Rpc;

        internal AcpConnection(Stream sending, Stream receiving, Action<JObject> update,
            Func<RequestPermissionRequest, CancellationToken, Task<RequestPermissionResponse>> permission, Action disconnected)
        {
            m_Rpc = new JsonRpc(new SessionUpdates(sending, receiving, update));
            m_Rpc.AddLocalRpcTarget(new PermissionRequests(permission));
            m_Rpc.Disconnected += (_, __) => disconnected();
            m_Rpc.StartListening();
        }

        internal Task<T> RequestAsync<T>(string method, object parameters, CancellationToken token) =>
            m_Rpc.InvokeWithParameterObjectAsync<T>(method, parameters, token);

        internal Task CancelAsync(CancelNotification notification) =>
            m_Rpc.NotifyWithParameterObjectAsync("session/cancel", notification);

        internal Task<PromptResponse> PromptAsync(PromptRequest request, CancellationToken token) =>
            RequestAsync<PromptResponse>("session/prompt", request, token);

        internal Task<NewSessionResponse> NewSessionAsync(NewSessionRequest request, CancellationToken token) =>
            RequestAsync<NewSessionResponse>("session/new", request, token);

        public void Dispose() => m_Rpc.Dispose();

        private sealed class SessionUpdates : NewLineDelimitedMessageHandler
        {
            private readonly Action<JObject> m_Update;

            internal SessionUpdates(Stream sending, Stream receiving, Action<JObject> update)
                : base(sending, receiving, new JsonMessageFormatter())
            {
                m_Update = update;
            }

            protected override async ValueTask<JsonRpcMessage> ReadCoreAsync(CancellationToken cancellationToken)
            {
                while (true)
                {
                    JsonRpcMessage message = await base.ReadCoreAsync(cancellationToken).ConfigureAwait(false);
                    if (!(message is JsonRpcRequest request) || !request.IsNotification || request.Method != "session/update")
                        return message;
                    if (request.NamedArguments != null)
                        m_Update(new JObject(request.NamedArguments.Select(pair => new JProperty(pair.Key, pair.Value))));
                }
            }
        }

        private sealed class PermissionRequests
        {
            private readonly Func<RequestPermissionRequest, CancellationToken, Task<RequestPermissionResponse>> m_Permission;

            internal PermissionRequests(Func<RequestPermissionRequest, CancellationToken, Task<RequestPermissionResponse>> permission) =>
                m_Permission = permission;

            [JsonRpcMethod("session/request_permission", UseSingleObjectParameterDeserialization = true)]
            public Task<RequestPermissionResponse> RequestAsync(RequestPermissionRequest request, CancellationToken cancellationToken = default) =>
                m_Permission(request, cancellationToken);
        }
    }
}
