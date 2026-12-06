import type { LatLng } from './geo';

/** 0.42.0 (§7): the points of a line being drawn, `[lat, lng]` pairs, as the server keeps them: at most 1,000, 6 decimals. */
export type LinePoint = [lat: number, lng: number];

export const MAX_LINE_POINTS = 1000;

const round6 = (v: number) => Math.round(v * 1e6) / 1e6;
const point = (p: LatLng): LinePoint => [round6(p.lat), round6(p.lng)];

/** A clicked point added to the end; the same list once it is full. */
export const addPoint = (points: LinePoint[], p: LatLng): LinePoint[] => (points.length >= MAX_LINE_POINTS ? points : [...points, point(p)]);

/** One point moved (dragged). */
export const movePoint = (points: LinePoint[], index: number, p: LatLng): LinePoint[] => points.map((x, i) => (i === index ? point(p) : x));

/** The last point taken off. */
export const undoPoint = (points: LinePoint[]): LinePoint[] => points.slice(0, -1);

/** A position as the form keeps it: 6 decimals. */
export const roundPosition = (p: LatLng): LatLng => ({ lat: round6(p.lat), lng: round6(p.lng) });
