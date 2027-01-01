import type { MigrationInfo } from 'kysely/migration';

// The same migration has shipped after Immich 3.1 and after Immich 3.2.
// On 3.3 it sorts between two upstream changes. Never rewrite a customer's
// Kysely ledger or erase processing jobs to put those names in order.
const upload = '1790985600000-DurableUploadProcessing';
const last31 = '1784836013770-MinFacePreferenceMigration';
const changes32 = [
  '1784986754473-ConvertUserPasswordEmptyStringToNull',
  '1784986754474-AlbumDescriptionNullable',
  '1786385711807-AlbumOwnerDeleteTrigger',
  '1786741078327-AddWorkflowLogsTable',
  '1786972746371-AssetOcrUpdatedAtTrigger',
  '1786972746372-AssetOcrSyncReset',
  '1787148183729-ClusterGroups',
  '1787148183730-DeleteMismatchedMemoryAssets',
];
const changes33 = [
  '1789419229196-ConvertUserOAuthIdEmptyStringToNull',
  '1790587508209-RenameGeoNamesCountries',
  '1790616293884-PersonSharing',
  '1790693088454-AddPersonUserTableSharedBySharedWithConstraint',
  '1792213725597-AddAssetFaceAssetState',
];
const upstream = [...changes32, ...changes33];
const ordered = [...upstream, upload].sort();
const histories = [
  // Inhouse 3.1, then optionally 3.2 and/or 3.3.
  [upload],
  [upload, ...changes32],
  [upload, ...upstream],
  // Inhouse installed on 3.2.
  [...changes32, upload],
  [...changes32, upload, ...changes33],
  // First installation over upstream Immich 3.3.
  upstream,
  [...upstream, upload],
];

type History = Pick<MigrationInfo, 'name' | 'executedAt'>;

function matches(actual: string[], expected: string[]) {
  return actual.length === expected.length && actual.every((name, index) => name === expected[index]);
}

export function isInhouseUploadHistory(error: unknown, migrations: readonly History[]) {
  if (!(error instanceof Error)) {
    return false;
  }
  const names = migrations.map(({ name }) => name);
  const boundary = 88;
  if (names[boundary - 1] !== last31 || !matches(names.slice(boundary), ordered)) {
    return false;
  }
  const executions = migrations
    .filter(({ executedAt }) => executedAt !== undefined)
    .map(({ name, executedAt }) => ({ name, time: executedAt!.getTime() }))
    .sort((a, b) => a.time - b.time || a.name.localeCompare(b.name));
  const applied = executions.map(({ name }) => name);
  if (
    executions.some(({ time }) => !Number.isFinite(time)) ||
    !matches(applied.slice(0, boundary), names.slice(0, boundary)) ||
    histories.every((expected) => !matches(applied.slice(boundary), expected))
  ) {
    return false;
  }

  // Only retry Kysely's precise ordering failure at the known first mismatch.
  const index = applied.findIndex((name, index) => name !== names[index]);
  return (
    index >= boundary &&
    error.message.startsWith(
      `corrupted migrations: expected previously executed migration ${applied[index]} to be at index ${index} but ${names[index]} was found in its place.`,
    )
  );
}
