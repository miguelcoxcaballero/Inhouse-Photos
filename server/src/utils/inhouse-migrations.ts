import type { MigrationInfo } from 'kysely';

// Inhouse 3.1 already applied this change after the last Immich 3.1 migration.
// The eight 3.2 migrations sort before it, despite shipping later. Preserve
// both the original ledger and the data in the receipt and work queue tables.
const upload = '1790985600000-DurableUploadProcessing';
const last31 = '1784836013770-MinFacePreferenceMigration';
const first32 = '1784986754473-ConvertUserPasswordEmptyStringToNull';
const last32 = '1787148183730-DeleteMismatchedMemoryAssets';

type History = Pick<MigrationInfo, 'name' | 'executedAt'>;

export function isInhouseUploadHistory(error: unknown, migrations: readonly History[]) {
  // A database error, a missing migration or a different ordering problem
  // must still fail closed. Kysely always checks for unknown executed names.
  if (
    !(error instanceof Error) ||
    !error.message.startsWith(`corrupted migrations: expected previously executed migration ${upload} to be at index `)
  ) {
    return false;
  }
  const names = migrations.map(({ name }) => name);
  const boundary = names.indexOf(last31) + 1;
  if (
    boundary < 1 ||
    names[boundary] !== first32 ||
    names[boundary + 7] !== last32 ||
    names.length !== boundary + 9 ||
    names.at(-1) !== upload
  ) {
    return false;
  }

  const applied = migrations
    .filter(({ executedAt }) => executedAt !== undefined)
    .map(({ name, executedAt }) => ({ name, time: executedAt!.getTime() }))
    .sort((a, b) => a.time - b.time || a.name.localeCompare(b.name));
  // These migrations are transactional. Permit the complete 3.1 prefix before
  // conversion or the complete 3.2 history after restarting, never a partial set.
  if (applied.length !== boundary + 1 && applied.length !== names.length) {
    return false;
  }
  const expected = [...names.slice(0, boundary), upload, ...names.slice(boundary, -1)];
  return applied.every(({ name, time }, index) => Number.isFinite(time) && name === expected[index]);
}
