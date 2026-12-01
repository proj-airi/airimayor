import type { PointedPlace } from "./place";

const kinds = ["building", "road", "water", "sewage", "cable", "point"];
const tag = /<clip\s([^<>]*)>([^<>]*)<\/clip>/y;
const attr = /(\w+)="([^"]*)"/g;
// A clip label is a short name. Anything longer is a model slip (half the
// reply inside one tag); leave it as text instead of a giant card.
const maxLabel = 40;

const readNumber = (value: string | undefined, valid: (parsed: number) => boolean): number | null => {
  if (value === undefined || value.trim().length === 0) {
    return null;
  }
  const parsed = Number(value);
  return valid(parsed) ? parsed : null;
};

const readInt = (value: string | undefined): number | null =>
  readNumber(value, (parsed) => Number.isInteger(parsed));

const readFloat = (value: string | undefined): number | null =>
  readNumber(value, (parsed) => Number.isFinite(parsed));

const readClip = (attrs: string, label: string, key: number): PointedPlace | null => {
  const values: Record<string, string> = {};
  attr.lastIndex = 0;
  let match: RegExpExecArray | null;
  while ((match = attr.exec(attrs)) !== null) {
    values[match[1]] = match[2];
  }
  const kind = values.kind ?? "";
  if (!kinds.includes(kind)) {
    return null;
  }
  const name = label.trim();
  if (name.length > maxLabel) {
    return null;
  }
  const title = name.length > 0 ? name : "Place";
  if (kind === "point") {
    const x = readFloat(values.x);
    const z = readFloat(values.z);
    if (x === null || z === null) {
      return null;
    }
    return { id: `clip-${key}`, kind, name: title, x, z, index: 0, version: 0 };
  }
  const index = readInt(values.index);
  const version = readInt(values.version);
  if (index === null || version === null) {
    return null;
  }
  const x = readFloat(values.x) ?? 0;
  const z = readFloat(values.z) ?? 0;
  const endX = readFloat(values.endX);
  const endZ = readFloat(values.endZ);
  return {
    id: `clip-${key}`,
    kind,
    name: title,
    x,
    z,
    index,
    version,
    endX: endX ?? undefined,
    endZ: endZ ?? undefined,
  };
};

export const readMessageClip = (source: string, start: number, end: number) => {
  tag.lastIndex = start;
  const match = tag.exec(source);
  if (match === null || tag.lastIndex > end) {
    return null;
  }
  return { end: tag.lastIndex, place: readClip(match[1], match[2], start) };
};
