import { describe, expect, it } from 'vitest';
import { DEFAULT_THEME } from '@mantine/core';
import {
  assetColour, assetFeatures, assetRankColours, clusterProperties, lineFeatures, permitColour, permitFeatures, placeFeatures,
  rankAsset, rankPermit, rankWork, workColour, workFeatures, workRankColours,
} from './layers';

const c = DEFAULT_THEME.colors;

describe('map colours (Exact values, Drawing)', () => {
  it('colours assets by status', () => {
    expect(assetColour('Active', null, 'status')).toBe(c.green[7]);
    expect(assetColour('UnderRepair', null, 'status')).toBe(c.orange[7]);
    expect(assetColour('Inactive', null, 'status')).toBe(c.gray[6]);
    expect(assetColour('InStorage', null, 'status')).toBe(c.blue[7]);
  });

  it('colours assets by health band, grey without a score', () => {
    expect(assetColour('Active', 'good', 'health')).toBe(c.green[7]);
    expect(assetColour('Active', 'fair', 'health')).toBe(c.lime[7]);
    expect(assetColour('Active', 'poor', 'health')).toBe(c.yellow[7]);
    expect(assetColour('Active', 'veryPoor', 'health')).toBe(c.orange[7]);
    expect(assetColour('UnderRepair', 'failing', 'health')).toBe(c.red[7]);
    expect(assetColour('Active', null, 'health')).toBe(c.gray[6]);
  });

  it('colours work and permits by status', () => {
    expect([workColour('Open'), workColour('InProgress'), workColour('OnHold')]).toEqual([c.blue[7], c.green[7], c.yellow[7]]);
    expect([permitColour('Requested'), permitColour('Approved'), permitColour('Issued'), permitColour('Suspended')]).toEqual([c.gray[6], c.blue[7], c.green[7], c.red[7]]);
  });

  it('gives a cluster the colour of its worst member (the highest rank)', () => {
    expect(clusterProperties).toEqual({ rank: ['max', ['get', 'rank']] });
    const worst = Math.max(rankAsset('Active', 'good', 'health'), rankAsset('Active', 'failing', 'health'));
    expect(worst).toBe(rankAsset('Active', 'failing', 'health'));
    expect(assetRankColours('health')[worst]).toBe(c.red[7]);
    expect(rankAsset('UnderRepair', null, 'status')).toBeGreaterThan(rankAsset('Active', null, 'status'));
    expect(rankAsset('Active', null, 'health')).toBeLessThan(rankAsset('Active', 'good', 'health'));
  });

  it('ranks overdue work above any status, and a cluster with overdue work red', () => {
    expect(rankWork('Open', true)).toBeGreaterThan(rankWork('InProgress', false));
    expect(rankWork('InProgress', true)).toBeGreaterThan(rankWork('Open', false));
    expect(rankWork('OnHold', true)).toBeGreaterThan(rankWork('OnHold', false));
    expect(workRankColours[rankWork('InProgress', true)]).toBe(c.red[7]);
    expect(workRankColours[rankWork('InProgress', false)]).toBe(c.green[7]);
    expect(rankPermit('Suspended')).toBeGreaterThan(rankPermit('Issued'));
  });
});

describe('GeoJSON from the map answers', () => {
  it('builds asset points with their colour and rank, longitude first', () => {
    const fc = assetFeatures([['a1', 'P-001', 30.05, 31.24, 'Active', 'failing']], 'health');
    expect(fc.features[0].geometry).toEqual({ type: 'Point', coordinates: [31.24, 30.05] });
    expect(fc.features[0].properties).toMatchObject({ id: 'a1', number: 'P-001', status: 'Active', band: 'failing', colour: c.red[7], rank: rankAsset('Active', 'failing', 'health') });
  });

  it('builds the squares with their counts', () => {
    const fc = placeFeatures([['location', 'l1', 'Packing Hall', 30.04, 31.23, 312]]);
    expect(fc.features[0].geometry).toEqual({ type: 'Point', coordinates: [31.23, 30.04] });
    expect(fc.features[0].properties).toMatchObject({ kind: 'location', id: 'l1', name: 'Packing Hall', count: 312 });
  });

  it('marks inherited work and permit points hollow (src above 3)', () => {
    const work = workFeatures([
      ['w1', 'WO-1', 30.0, 31.0, 'Open', 'High', '2026-12-05', true, false, 1],
      ['w2', 'WO-2', 30.0, 31.0, 'InProgress', 'Low', null, false, true, 3],
      ['w3', 'WO-3', 30.0, 31.0, 'OnHold', 'Low', null, false, true, 4],
      ['w4', 'WO-4', 30.0, 31.0, 'OnHold', 'Low', null, false, true, 6],
    ]);
    expect(work.features.map((f) => f.properties.hollow)).toEqual([false, false, true, true]);
    expect(work.features[0].properties).toMatchObject({ id: 'w1', overdue: true, colour: c.blue[7], rank: rankWork('Open', true) });
    const permits = permitFeatures([['p1', 'PTW-1', 'w1', 30.0, 31.0, 'Issued', '2026-12-07T10:00:00Z', 5]]);
    expect(permits.features[0].properties).toMatchObject({ id: 'p1', workOrderId: 'w1', status: 'Issued', hollow: true, colour: c.green[7] });
  });

  it('draws a linear asset as a line with its defects: a point as a marker, a segment as its stretch', () => {
    const line: [number, number][] = [[30.0, 31.0], [30.0, 31.01], [30.01, 31.01]];
    const fc = lineFeatures([['a6', 'WM-01', 0, 4, line, [['w1', 'WO-1', 1, null], ['w2', 'WO-2', 1, 3]]]]);
    const kinds = fc.features.map((f) => [f.properties.kind, f.geometry.type]);
    expect(kinds).toEqual([['line', 'LineString'], ['defect', 'Point'], ['defect', 'LineString']]);
    expect(fc.features[0].geometry).toMatchObject({ coordinates: [[31.0, 30.0], [31.01, 30.0], [31.01, 30.01]] });
    expect(fc.features[1].properties).toMatchObject({ id: 'w1', number: 'WO-1', assetId: 'a6' });
    expect((fc.features[2].geometry as { coordinates: number[][] }).coordinates).toHaveLength(3);
  });
});
