// Single owner of chat view state. Rule: a fresh mount hydrates the
// transcript from the state snapshot; afterwards lines only grow via live
// events, same-session snapshots only patch the chrome (status/busy/pending/
// plan). This keeps the two C# sources from diverging in the UI.

import { useEffect, useRef, useState } from "react";
import { agentEvents$, agentState$, interruptTurn, sendChatMessage } from "mods/bindings";
import type { AgentSnapshot, AgentWireEvent, ChatLine, ConversationState, PlanEntry } from "./chat-types";
import { applyWireEvent, emptyTranscript, hydrateTranscript } from "./transcript";

export interface ChatModel {
  session: string;
  lines: ChatLine[];
  status: string;
  busy: boolean;
  pending: number;
  plan: PlanEntry[] | null;
  conversation?: ConversationState;
  notice?: string;
  send: (text: string) => void;
  interrupt: () => void;
}

const isActiveStatus = (status: string): boolean =>
  status === "Thinking" || status === "Working";

const parseSnapshot = (json: string): AgentSnapshot | null => {
  try {
    const parsed = JSON.parse(json) as AgentSnapshot;
    if (!parsed || typeof parsed !== "object" || !Array.isArray(parsed.messages)) {
      return null;
    }
    return parsed;
  } catch {
    return null;
  }
};

const parsePlan = (value: unknown): PlanEntry[] | null => {
  if (typeof value === "string") {
    try {
      value = JSON.parse(value);
    } catch {
      return null;
    }
  }
  if (value == null || typeof value !== "object") {
    return null;
  }
  const raw = (value as { entries?: unknown }).entries;
  if (!Array.isArray(raw)) {
    return null;
  }
  const entries: PlanEntry[] = [];
  for (const item of raw) {
    if (item == null || typeof item !== "object") {
      continue;
    }
    const record = item as { content?: unknown; priority?: unknown; status?: unknown };
    const priority = record.priority;
    const status = record.status;
    if (typeof record.content !== "string" || record.content.trim().length === 0) {
      continue;
    }
    if (priority !== "high" && priority !== "medium" && priority !== "low") {
      continue;
    }
    if (status !== "pending" && status !== "in_progress" && status !== "completed") {
      continue;
    }
    entries.push({ content: record.content, priority, status });
  }
  return entries.length === 0 ? null : entries;
};

const parseEvent = (json: string): AgentWireEvent | null => {
  try {
    const parsed = JSON.parse(json) as AgentWireEvent;
    if (!parsed || typeof parsed.kind !== "string") {
      return null;
    }
    return parsed;
  } catch {
    return null;
  }
};

export const useChat = (): ChatModel => {
  const [session, setSession] = useState("");
  const [transcript, setTranscript] = useState(emptyTranscript);
  const [status, setStatus] = useState("Idle");
  const [busy, setBusy] = useState(false);
  const [pending, setPending] = useState(0);
  const [plan, setPlan] = useState<PlanEntry[] | null>(null);
  const sessionRef = useRef("");
  const [snapshot, setSnapshot] = useState<AgentSnapshot | null>(null);

  useEffect(() => {
    const receiveSnapshot = (json: string) => {
      const next = parseSnapshot(json);
      if (!next) return;
      setSnapshot(next);
      const nextSession = next.session || "";
      if (nextSession !== sessionRef.current) {
        sessionRef.current = nextSession;
        setSession(nextSession);
        setTranscript(hydrateTranscript(next.messages));
      }
      setStatus(next.status);
      setBusy(next.busy);
      setPending(next.pendingInputs ?? 0);
      setPlan(parsePlan(next.plan));
    };
    const stateSubscription = agentState$.subscribe(receiveSnapshot);
    receiveSnapshot(stateSubscription.value);
    const eventsSubscription = agentEvents$.subscribe((json) => {
      const event = parseEvent(json);
      if (!event || (event.session && event.session !== sessionRef.current)) {
        return;
      }
      setTranscript((current) => applyWireEvent(current, event));
      switch (event.kind) {
        case "user":
          setBusy(true);
          break;
        case "delta":
          setBusy(true);
          break;
        case "tool":
          setBusy(true);
          break;
        case "status": {
          const next = event.status ?? event.text;
          setStatus(next);
          setBusy(isActiveStatus(next));
          break;
        }
        case "error":
          setBusy(false);
          break;
        case "turn":
          setBusy(false);
          break;
        case "plan":
          setPlan(parsePlan(event.text));
          break;
      }
    });
    return () => {
      stateSubscription.dispose();
      eventsSubscription.dispose();
    };
  }, []);

  return {
    session,
    lines: transcript.lines,
    status,
    busy,
    pending,
    plan,
    conversation: snapshot?.conversation,
    notice: snapshot?.notice,
    send: (text: string) => {
      if (!sessionRef.current || snapshot?.conversation?.ready === false) {
        return;
      }
      sendChatMessage(text);
      setBusy(true);
    },
    interrupt: () => {
      interruptTurn();
    },
  };
};
