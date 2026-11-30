import assert from "node:assert/strict";
import { readMessageClip } from "./clips.ts";

const building = '<clip kind="building" index="18432" version="7">the school</clip>';
const prefix = "I placed ";
const source = prefix + building + " today.";
const clip = readMessageClip(source, prefix.length, source.length);
assert.equal(clip?.end, prefix.length + building.length);
assert.equal(clip?.place?.kind, "building");
assert.equal(clip?.place?.name, "the school");
assert.equal(clip?.place?.index, 18432);
assert.equal(clip?.place?.version, 7);
assert.equal(readMessageClip(source, 0, source.length), null);
assert.equal(readMessageClip(source, prefix.length, prefix.length + building.length - 1), null);

const coordinates = '<clip kind="point" x="455" z="-70">here</clip>';
const point = readMessageClip(coordinates, 0, coordinates.length);
assert.equal(point?.place?.kind, "point");
assert.equal(point?.place?.x, 455);
assert.equal(point?.place?.z, -70);

for (const malformed of [
  '<clip kind="castle" index="1" version="2">nope</clip>',
  '<clip kind="building">no ids</clip>',
  '<clip kind="point" x="1">no z</clip>',
  '<clip kind="building" index="1" version="2">this label keeps going and going past forty characters</clip>',
]) {
  assert.deepEqual(readMessageClip(malformed, 0, malformed.length), { end: malformed.length, place: null });
}
const unclosed = '<clip kind="point" x="455" z="-70">open tag';
assert.equal(readMessageClip(unclosed, 0, unclosed.length), null);
