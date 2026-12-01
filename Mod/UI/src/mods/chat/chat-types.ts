import type { PointedPlace } from "./place";

// Wire shapes from AgentUISystem plus the UI-side transcript model.
// The transcript is a flat append-only log; snapshots only hydrate it on
// session switch, live events append to it. See transcript.ts.

export interface StateMessage {
  role: string;
  text: string;
  tool?: string | null;
  callId?: string;
  status?: string;
  places?: unknown;
}

export type PlanPriority = "high" | "medium" | "low";
export type PlanStatus = "pending" | "in_progress" | "completed";

export interface PlanEntry {
  content: string;
  priority: PlanPriority;
  status: PlanStatus;
}

export interface ConversationState {
  id?: string;
  title?: string;
  mayor: string;
  mayors: string[];
  save?: string;
  ready: boolean;
  decision: boolean;
  canFork: boolean;
  chats: { id: string; title?: string; mayor: string }[];
}

export interface AgentSnapshot {
  status: string;
  busy: boolean;
  pendingInputs: number;
  conversation?: ConversationState;
  notice?: string;
  session: string;
  plan?: unknown;
  messages: StateMessage[];
}

export type WireEventKind =
  | "delta"
  | "tool"
  | "city_receipt"
  | "status"
  | "user"
  | "error"
  | "turn"
  | "plan";

export interface AgentWireEvent {
  kind: WireEventKind;
  session?: string;
  text: string;
  tool?: string;
  status?: string;
  image?: string;
  callId?: string;
  result?: string;
  places?: unknown;
}

export type ToolRowState = "running" | "done" | "error" | "interrupted";
export type CityReceiptState = "pending" | "applied" | "rejected" | "partial";

export type ChatLine =
  | { id: number; kind: "user"; text: string; places: PointedPlace[] }
  | { id: number; kind: "assistant"; text: string; streaming: boolean }
  | {
      id: number;
      kind: "tool";
      name: string;
      args: string;
      result: string | null;
      image: string | null;
      state: ToolRowState;
      callId?: string;
    }
  | { id: number; kind: "city_receipt"; callId: string; state: CityReceiptState; text: string }
  | { id: number; kind: "error"; text: string };
