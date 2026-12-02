import { useState } from "react";
import { conversationCommand } from "mods/bindings";
import type { ConversationState } from "./chat-types";
import { useChatText } from "./locale";
import styles from "./chat.module.scss";

interface Props {
  conversation: ConversationState;
  busy: boolean;
}

export const ConversationControls = ({ conversation, busy }: Props) => {
  const text = useChatText();
  const [menu, setMenu] = useState<"list" | "mayor" | "closed" | null>(null);
  const [renameId, setRenameId] = useState<string | null>(null);
  const [draft, setDraft] = useState("");
  const unnamed = text("Conversation.Untitled", "Untitled conversation");
  const activeMenu = menu ?? (!conversation.id && conversation.chats.length ? "list" : "closed");
  const mayorName = (key: string) => key.startsWith("acp:")
    ? key.slice(4) || text("Conversation.External", "External mayor")
    : text("Conversation.BuiltIn", "Built-in mayor");

  const saveRename = (chatId: string) => {
    if (!draft.trim()) return;
    conversationCommand("rename", chatId, draft);
    setRenameId(null);
  };

  return (
    <div className={styles.conversationControls}>
      <div className={styles.conversationActions}>
        <button type="button" aria-expanded={activeMenu === "list"}
          onClick={() => setMenu(activeMenu === "list" ? "closed" : "list")}>
          {text("Conversation.List", "Conversations")}
        </button>
        <button type="button" aria-expanded={activeMenu === "mayor"}
          onClick={() => setMenu(activeMenu === "mayor" ? "closed" : "mayor")}>
          {mayorName(conversation.mayor)}
        </button>
      </div>
      {activeMenu === "list" && (
        <div className={styles.conversationList}>
          <button type="button" disabled={busy} onClick={() => {
            conversationCommand("new");
            setMenu("closed");
          }}>{text("Conversation.New", "New conversation")}</button>
          {conversation.chats.map((chat) => (
            <div key={chat.id} className={styles.conversationRow}>
              {renameId === chat.id ? (
                <div className={styles.conversationRename}>
                  <input type="text" value={draft} onChange={(event) => setDraft(event.target.value)}
                    aria-label={text("Conversation.Rename", "Rename")} />
                  <button type="button" disabled={!draft.trim()} onClick={() => saveRename(chat.id)}>
                    {text("Conversation.Save", "Save")}
                  </button>
                  <button type="button" onClick={() => setRenameId(null)}>{text("Conversation.Cancel", "Cancel")}</button>
                </div>
              ) : (
                <>
                  <button className={styles.conversationName} type="button" disabled={busy}
                    aria-current={chat.id === conversation.id}
                    onClick={() => { conversationCommand("open", chat.id); setMenu("closed"); }}
                    title={chat.title || unnamed}>
                    <span>{chat.title || unnamed}</span>
                    <small>{mayorName(chat.mayor)}</small>
                  </button>
                  <button type="button" onClick={() => { setRenameId(chat.id); setDraft(chat.title ?? ""); }}>
                    {text("Conversation.Rename", "Rename")}
                  </button>
                </>
              )}
            </div>
          ))}
        </div>
      )}
      {activeMenu === "mayor" && (
        <div className={styles.conversationList} aria-label={text("Conversation.SwitchMayor", "Switch mayor")}>
          {conversation.mayors.map((mayor) => (
            <button key={mayor} type="button" aria-current={mayor === conversation.mayor} disabled={busy}
              onClick={() => { conversationCommand("mayor", mayor); setMenu("closed"); }}>
              {mayorName(mayor)}
            </button>
          ))}
        </div>
      )}
      {conversation.decision && (
        <div className={styles.conversationDecision}>
          <div>{text("Conversation.EarlierSave", "The city and this conversation are at different points.")}</div>
          {conversation.save && <strong>{conversation.save}</strong>}
          <div className={styles.conversationActions}>
            <button type="button" disabled={busy} onClick={() => conversationCommand("continue")}>
              {text("Conversation.Continue", "Continue in this save")}
            </button>
            {conversation.canFork && (
              <button type="button" disabled={busy} onClick={() => conversationCommand("fork")}>
                {text("Conversation.Fork", "Branch from this save")}
              </button>
            )}
          </div>
        </div>
      )}
    </div>
  );
};
