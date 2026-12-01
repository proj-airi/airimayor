# Resume a city's conversations from its saves

Status: accepted

Use the game's city session GUID for the city's conversation index and one local checkpoint history for each conversation. A native save stores a version, its parent version, and the selected conversation and checkpoint IDs. Manual saves and autosaves use the same path and can point to the same checkpoint. Opening a save with an older checkpoint offers the latest conversation and, when the original mayor can reproduce that position, a branch at the checkpoint. The city list can also reopen, start, and rename conversations.

Under `ModsData/airimayor/conversations/v1/<city>`, `chats.json` holds conversation metadata and each mayor's last position. Completed turns write immutable transcript changes and any built-in Harness state before advancing the index. The built-in mayor keeps the saved history, summary, and provider routing identity for its connection. ACP reopens the same session with `session/resume` or `session/load` and uses an issued cursor for a historical fork. A switch keeps the conversation ID and transfers recent completed dialogue the destination has yet to receive. Each mayor retains its own native state.

Titles belong to the conversation. An ACP mayor can publish title changes and receive a player's rename when it advertises title support. The built-in mayor can name a conversation after its first completed turn in a separate request. This supersedes the transient chat lifetime in [0007](0007-session-lifecycle.md).
