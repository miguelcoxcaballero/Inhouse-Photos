import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { isInhouseUploadHistory } from 'src/utils/inhouse-migrations.js';

describe('Inhouse upload history', () => {
  const upload = '1790985600000-DurableUploadProcessing';
  const names = readdirSync(join(process.cwd(), 'src/schema/migrations'))
    .filter((name) => name.endsWith('.ts'))
    .map((name) => name.slice(0, -3))
    .sort();
  const upstream = names.filter((name) => name !== upload);
  const v31 = upstream.slice(0, 88);
  const v32 = upstream.slice(88, 96);
  const v33 = upstream.slice(96, 101);
  const v34 = upstream.slice(101);
  const before = [...v31, upload];
  const after = [...before, ...v32];
  const v32Install = [...v31, ...v32, upload];
  const history = (applied: string[]) =>
    names.map((name) => {
      const index = applied.indexOf(name);
      return { name, executedAt: index === -1 ? undefined : new Date(5000 + index) };
    });
  const failure = (applied: string[]) => {
    const index = applied.findIndex((name, index) => name !== names[index]);
    return new Error(
      `corrupted migrations: expected previously executed migration ${applied[index]} to be at index ${index} but ${names[index]} was found in its place.`,
    );
  };

  it('recognises each known install order before and after a restart', () => {
    expect(names).toHaveLength(105);
    for (const previous of [
      before,
      after,
      [...after, ...v33],
      v32Install,
      [...v32Install, ...v33],
      [...v31, ...v32, ...v33],
      [...v31, ...v32, ...v33, upload],
      [...after, ...v33, ...v34],
      [...v32Install, ...v33, ...v34],
      [...v31, ...v32, ...v33, upload, ...v34],
      upstream,
      [...upstream, upload],
    ]) {
      expect(isInhouseUploadHistory(failure(previous), history(previous))).toBe(true);
    }
  });

  it('keeps new installations and strictly ordered history on the normal path', () => {
    for (const previous of [[], names, names.slice(0, -1), v31, [...v31, ...v32]]) {
      expect(isInhouseUploadHistory(failure(before), history(previous))).toBe(false);
    }
  });

  it('rejects different errors, including errors about the wrong index', () => {
    for (const cause of [
      undefined,
      failure(before).message,
      new Error('SQL failed'),
      new Error('migration is missing'),
      failure(v32Install),
    ]) {
      expect(isInhouseUploadHistory(cause, history(before))).toBe(false);
    }
  });

  it('rejects gaps, reordering and incomplete migrations', () => {
    for (const applied of [
      before.slice(1),
      [before[1], before[0], ...before.slice(2)],
      [...before, v32[0]],
      [...after, ...v33.slice(0, -1)],
      [...v32Install, v33[0]],
      [...after, ...v33, v34[0]],
      [...v32Install, ...v33, v34[2], v34[1], v34[0]],
      [...upstream.slice(0, -1), upload],
      [...after.slice(0, -2), after.at(-1)!, after.at(-2)!],
    ]) {
      expect(isInhouseUploadHistory(failure(applied), history(applied))).toBe(false);
    }
  });

  it('rejects unrecognised future changes and invalid timestamps', () => {
    const rows = history(after);
    expect(isInhouseUploadHistory(failure(after), [...rows, { name: 'future' }])).toBe(false);
    const changed = history(before);
    changed[97].name = 'unexpected';
    expect(isInhouseUploadHistory(failure(before), changed)).toBe(false);
    rows[0].executedAt = new Date(NaN);
    expect(isInhouseUploadHistory(failure(after), rows)).toBe(false);
  });
});
