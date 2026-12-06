import { describe, expect, it } from 'vitest';
import { assetRankColours, workRankColours } from '@/map/layers';
import { assetSource, lineLayers, placeLayers, selectionSource, SQUARE_IMAGE, squareImage, workSource } from './mapSources';

/**
 * 0.42.0: the sources the Map page hands to MapView. MapView adds a source's layers and cluster colours once, when the id is new, so a
 * change of "Colour by" must come with a new id (review of Task 12): the status list of rank colours is shorter than the health one.
 */
describe('asset source', () => {
  it('has a new id for each colour mode, with that mode\'s rank colours', () => {
    const status = assetSource([], 'status');
    const health = assetSource([], 'health');
    expect(status.id).toBe('assets-status');
    expect(health.id).toBe('assets-health');
    expect(status.cluster?.rankColours).toEqual(assetRankColours('status'));
    expect(health.cluster?.rankColours).toEqual(assetRankColours('health'));
    expect(status.cluster!.rankColours.length).not.toBe(health.cluster!.rankColours.length);
  });

  it('colours the points by the mode', () => {
    const rows: [string, string, number, number, string, 'failing' | null][] = [['a1', 'P-01', 30, 31, 'Active', 'failing']];
    const by = (src: ReturnType<typeof assetSource>) => (src.data as { features: { properties: { colour: string } }[] }).features[0].properties.colour;
    expect(by(assetSource(rows, 'status'))).toBe(assetRankColours('status')[1]);
    expect(by(assetSource(rows, 'health'))).toBe(assetRankColours('health')[5]);
  });
});

describe('other sources', () => {
  it('clusters work by rank, with a red ring on overdue jobs', () => {
    const work = workSource([['w1', 'WO-1', 30, 31, 'Open', 'High', null, true, false, 3]]);
    expect(work.id).toBe('work');
    expect(work.cluster?.rankColours).toEqual(workRankColours);
    expect(work.layers?.some((l) => l.id === 'work-overdue')).toBe(true);
  });

  it('draws lines 4 px, a point defect as a red marker and a segment defect as an 8 px red line', () => {
    const layers = lineLayers('lines');
    const line = layers.find((l) => l.id === 'lines-line') as { paint: Record<string, unknown> };
    const segment = layers.find((l) => l.id === 'lines-defect-segment') as { paint: Record<string, unknown> };
    expect(line.paint['line-width']).toBe(4);
    expect(segment.paint['line-width']).toBe(8);
    expect(layers.some((l) => l.id === 'lines-defect-point' && l.type === 'circle')).toBe(true);
  });

  it('shows squares with their count', () => {
    const layers = placeLayers('places');
    expect(layers).toHaveLength(1);
    expect((layers[0] as { layout: Record<string, unknown> }).layout['icon-image']).toBe(SQUARE_IMAGE);
  });

  it('makes the square image: white inside, a dark edge', () => {
    const img = squareImage();
    expect(img.width).toBe(16);
    expect(img.data).toHaveLength(16 * 16 * 4);
    expect([...img.data.slice(0, 4)]).not.toEqual([255, 255, 255, 255]);
    const middle = (8 * 16 + 8) * 4;
    expect([...img.data.slice(middle, middle + 4)]).toEqual([255, 255, 255, 255]);
  });

  it('draws the selected area, closed', () => {
    const rect = selectionSource({ kind: 'rectangle', a: { lat: 30, lng: 31 }, b: { lat: 30.01, lng: 31.01 } }, []);
    const ring = (rect.data as { features: { geometry: { coordinates: number[][][] } }[] }).features[0].geometry.coordinates[0];
    expect(ring).toHaveLength(5);
    expect(ring[0]).toEqual(ring[4]);
  });
});
