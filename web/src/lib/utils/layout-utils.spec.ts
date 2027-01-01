import { scaleToCover, scaleToFit } from '$lib/utils/container-utils';
import { fitDayRow, getJustifiedLayoutFromAssets, justifiedLayout } from '$lib/utils/layout-utils';
import { timelineAssetFactory } from '@test-data/factories/asset-factory';

describe('scaleToFit', () => {
  const tests = [
    {
      name: 'landscape image in square container',
      dimensions: { width: 2000, height: 1000 },
      container: { width: 500, height: 500 },
      expected: { width: 500, height: 250 },
    },
    {
      name: 'portrait image in square container',
      dimensions: { width: 1000, height: 2000 },
      container: { width: 500, height: 500 },
      expected: { width: 250, height: 500 },
    },
    {
      name: 'square image in square container',
      dimensions: { width: 1000, height: 1000 },
      container: { width: 500, height: 500 },
      expected: { width: 500, height: 500 },
    },
    {
      name: 'landscape image in landscape container',
      dimensions: { width: 1600, height: 900 },
      container: { width: 800, height: 600 },
      expected: { width: 800, height: 450 },
    },
    {
      name: 'portrait image in portrait container',
      dimensions: { width: 900, height: 1600 },
      container: { width: 600, height: 800 },
      expected: { width: 450, height: 800 },
    },
    {
      name: 'image matches container exactly',
      dimensions: { width: 500, height: 300 },
      container: { width: 500, height: 300 },
      expected: { width: 500, height: 300 },
    },
    {
      name: 'image smaller than container scales up',
      dimensions: { width: 100, height: 50 },
      container: { width: 400, height: 400 },
      expected: { width: 400, height: 200 },
    },
  ];

  for (const { name, dimensions, container, expected } of tests) {
    it(`should handle ${name}`, () => {
      expect(scaleToFit(dimensions, container)).toEqual(expected);
    });
  }

  const unmeasurable = [
    { name: 'zero width and height', dimensions: { width: 0, height: 0 } },
    { name: 'zero width', dimensions: { width: 0, height: 1000 } },
    { name: 'zero height', dimensions: { width: 1000, height: 0 } },
  ];

  for (const { name, dimensions } of unmeasurable) {
    it(`should return an empty size for ${name}`, () => {
      expect(scaleToFit(dimensions, { width: 500, height: 500 })).toEqual({ width: 0, height: 0 });
      expect(scaleToCover(dimensions, { width: 500, height: 500 })).toEqual({ width: 0, height: 0 });
    });
  }
});

describe('small photo groups', () => {
  it.each([
    [374, 100, 5],
    [304, 100, 4],
    [1004, 235, 5],
    [1390, 235, 7],
  ])('keeps a nearly complete row together at %i px', (rowWidth, rowHeight, count) => {
    const photos = timelineAssetFactory.buildList(count, { ratio: 1 });
    const options = fitDayRow(photos, { rowWidth, rowHeight, spacing: 2, heightTolerance: 0.5 });
    for (const layout of [getJustifiedLayoutFromAssets, justifiedLayout]) {
      const boxes = layout(photos, options);
      expect(boxes.getTop(count - 1)).toBe(0);
      expect(boxes.getWidth(0)).toBeGreaterThanOrEqual(64);
      expect(boxes.getLeft(count - 1) + boxes.getWidth(count - 1)).toBeCloseTo(rowWidth, 0);
    }
  });
  it.each([
    [1, 1],
    [1, 1, 1, 1, 1, 1, 1],
    [1, 1, 1, 1, 0.3],
    [1, 1, 0],
    [1, NaN, 1],
    [1, 5, 1],
    Array.from({ length: 30 }, () => 1),
  ])('retains ordinary spacing for large or narrow groups', (...ratios) => {
    const photos = ratios.map((ratio) => timelineAssetFactory.build({ ratio }));
    const options = { rowWidth: 374, rowHeight: 100, spacing: 2, heightTolerance: 0.5 };
    expect(fitDayRow(photos, options)).toBe(options);
  });
});
