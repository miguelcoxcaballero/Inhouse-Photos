import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { isInhouseUploadHistory } from 'src/utils/inhouse-migrations';
import { describe, expect, it } from 'vitest';

describe('Inhouse upload history', () => {
  const upload = '1790985600000-DurableUploadProcessing';
  const error = new Error(
    `corrupted migrations: expected previously executed migration ${upload} to be at index 88 but another was found`,
  );
  const names = readdirSync(join(process.cwd(), 'src/schema/migrations'))
    .filter((name) => name.endsWith('.ts'))
    .map((name) => name.slice(0, -3))
    .sort();
  const boundary = names.indexOf('1784986754473-ConvertUserPasswordEmptyStringToNull');
  const before = [...names.slice(0, boundary), upload];
  const after = [...before, ...names.slice(boundary, -1)];
  const history = (applied: string[]) =>
    names.map((name) => {
      const index = applied.indexOf(name);
      return { name, executedAt: index === -1 ? undefined : new Date(5000 + index) };
    });

  it('recognises the real durable queue on 3.1 and a subsequent restart on 3.2', () => {
    expect(names).toHaveLength(97);
    expect(isInhouseUploadHistory(error, history(before))).toBe(true);
    expect(isInhouseUploadHistory(error, history(after))).toBe(true);
  });

  it('keeps new installations and unmodified upstream history on the normal path', () => {
    for (const previous of [[], names, names.slice(0, -1), names.slice(0, boundary)]) {
      expect(isInhouseUploadHistory(error, history(previous))).toBe(false);
    }
  });

  it('does not convert another migration error into an ordered upgrade', () => {
    for (const cause of [undefined, error.message, new Error('SQL failed'), new Error('migration is missing')]) {
      expect(isInhouseUploadHistory(cause, history(before))).toBe(false);
    }
  });

  it('rejects gaps, reordering and incomplete 3.2 execution', () => {
    for (const applied of [
      before.slice(1),
      [before[1], before[0], ...before.slice(2)],
      [...before, names[boundary]],
      [...after.slice(0, -2), after.at(-1)!, after.at(-2)!],
    ]) {
      expect(isInhouseUploadHistory(error, history(applied))).toBe(false);
    }
  });

  it('rejects unrecognised future changes and invalid timestamps', () => {
    const rows = history(after);
    expect(isInhouseUploadHistory(error, [...rows, { name: 'future' }])).toBe(false);
    rows[0].executedAt = new Date(NaN);
    expect(isInhouseUploadHistory(error, rows)).toBe(false);
  });
});
