using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Extensions.AI;

namespace airimayor.Agent
{
    internal static class ConversationTransfer
    {
        internal static ChatMessage[] Messages(SessionUpdate[] history) => Recent(history)
            .Select(update => new ChatMessage(update.Kind == "user" ? ChatRole.User : ChatRole.Assistant, update.Text))
            .ToArray();

        internal static string Text(SessionUpdate[] history)
        {
            var recent = Recent(history);
            return recent.Length == 0 ? null : string.Join("\n\n", recent.Select(Label));
        }

        private static SessionUpdate[] Recent(SessionUpdate[] messages)
        {
            const int limit = 16 * 1024;
            if (messages == null || messages.Length == 0) return Array.Empty<SessionUpdate>();
            var selected = new List<SessionUpdate>();
            int bytes = 0;
            for (int i = messages.Length - 1; i >= 0; i--)
            {
                SessionUpdate message = messages[i];
                bytes += Encoding.UTF8.GetByteCount(Label(message)) + 2;
                if (bytes > limit) break;
                selected.Add(message);
            }
            selected.Reverse();
            return selected.ToArray();
        }

        private static string Label(SessionUpdate message) =>
            (message.Kind == "user" ? "Player: " : "Mayor: ") + message.Text;
    }
}
