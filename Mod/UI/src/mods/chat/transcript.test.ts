import assert from "node:assert/strict";
import { applyWireEvent, emptyTranscript, hydrateTranscript } from "./transcript.ts";

let merged = emptyTranscript;
merged = applyWireEvent(merged, {
  kind: "tool",
  callId: "call-1",
  tool: "city_get_demand",
  text: "{}",
  status: "Working",
});
merged = applyWireEvent(merged, {
  kind: "tool",
  callId: "call-1",
  text: "{\"limit\":16}",
  status: "Working",
});
merged = applyWireEvent(merged, {
  kind: "tool",
  callId: "call-1",
  text: "{\"limit\":16}",
  status: "Idle",
  result: "{\"residential\":1}",
});
assert.equal(merged.lines.length, 1);
const row = merged.lines[0];
assert.equal(row.kind, "tool");
if (row.kind === "tool") {
  assert.equal(row.name, "city_get_demand");
  assert.equal(row.args, "{\"limit\":16}");
  assert.equal(row.result, "{\"residential\":1}");
  assert.equal(row.state, "done");
}

let builtin = emptyTranscript;
builtin = applyWireEvent(builtin, {
  kind: "tool",
  tool: "list_buildings",
  text: "{\"limit\":1}",
  status: "Idle",
});
builtin = applyWireEvent(builtin, {
  kind: "tool",
  tool: "list_buildings",
  text: "one building",
  status: "Idle",
});
assert.equal(builtin.lines.length, 1);
const closed = builtin.lines[0];
assert.equal(closed.kind, "tool");
if (closed.kind === "tool") {
  assert.equal(closed.name, "list_buildings");
  assert.equal(closed.args, "{\"limit\":1}");
  assert.equal(closed.result, "one building");
  assert.equal(closed.state, "done");
}

let pointed = emptyTranscript;
pointed = applyWireEvent(pointed, {
  kind: "user",
  text: "",
  places: [{ id: "p1", kind: "point", name: "Point 1", x: 455, z: -70, index: 0, version: 0 }],
});
assert.equal(pointed.lines.length, 1);
const pointedLine = pointed.lines[0];
assert.equal(pointedLine.kind, "user");
if (pointedLine.kind === "user") {
  assert.equal(pointedLine.text, "");
  assert.equal(pointedLine.places.length, 1);
  assert.equal(pointedLine.places[0].name, "Point 1");
  assert.equal(pointedLine.places[0].x, 455);
}

const pendingReceipt = applyWireEvent(emptyTranscript, {
  kind: "city_receipt",
  callId: "save-1",
  text: "",
  status: "Working",
});
assert.deepEqual(pendingReceipt.lines, [
  { id: 0, kind: "city_receipt", callId: "save-1", state: "pending", text: "" },
]);
const receiptWithTurn = applyWireEvent(pendingReceipt, { kind: "turn", text: "" });
assert.deepEqual(receiptWithTurn.lines, pendingReceipt.lines);
const rejectedReceipt = applyWireEvent(receiptWithTurn, {
  kind: "city_receipt",
  callId: "save-1",
  text: "The road overlaps an existing building.",
  status: "Error",
});
assert.deepEqual(rejectedReceipt.lines, [
  { id: 0, kind: "city_receipt", callId: "save-1", state: "rejected", text: "The road overlaps an existing building." },
]);
assert.deepEqual(
  hydrateTranscript([
    { role: "city_receipt", callId: "save-2", status: "Idle", text: "Built two roads." },
    { role: "city_receipt", callId: "save-3", status: "Interrupted", text: "One road was built. Review the remaining proposal." },
  ]).lines,
  [
    { id: 0, kind: "city_receipt", callId: "save-2", state: "applied", text: "Built two roads." },
    { id: 1, kind: "city_receipt", callId: "save-3", state: "partial", text: "One road was built. Review the remaining proposal." },
  ],
);

const openMarkdown = applyWireEvent(emptyTranscript, { kind: "delta", text: "SHA-256: `1E29" });
const receiptDuringReply = applyWireEvent(openMarkdown, {
  kind: "city_receipt", callId: "save-4", status: "Idle", text: "Road updated.",
});
const closedMarkdown = applyWireEvent(receiptDuringReply, { kind: "delta", text: "C36B`." });
assert.deepEqual(closedMarkdown.lines, [
  { id: 0, kind: "assistant", text: "SHA-256: `1E29C36B`.", streaming: true },
  { id: 1, kind: "city_receipt", callId: "save-4", state: "applied", text: "Road updated." },
]);
const nextReply = applyWireEvent(
  applyWireEvent(closedMarkdown, { kind: "turn", text: "" }),
  { kind: "delta", text: "Next turn." },
);
assert.equal(nextReply.lines.length, 3);
assert.deepEqual(nextReply.lines[2], { id: 2, kind: "assistant", text: "Next turn.", streaming: true });

assert.deepEqual(hydrateTranscript([{ role: "assistant", tool: null, text: "    rg city.osm\n" }]).lines, [
  { id: 0, kind: "assistant", text: "    rg city.osm\n", streaming: false },
]);
