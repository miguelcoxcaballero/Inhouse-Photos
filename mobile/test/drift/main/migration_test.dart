// dart format width=80
// ignore_for_file: unused_import
import 'package:drift/drift.dart';
import 'package:drift_dev/api/migrations_native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/data/db/main/database.dart';
import 'package:immich_mobile/domain/models/timeline.model.dart';
import 'package:immich_mobile/infrastructure/repositories/timeline.repository.dart';
import 'package:immich_mobile/utils/migration.dart';
import 'package:intl/date_symbol_data_local.dart';

import 'generated/schema.dart';
import 'generated/schema_v1.dart' as v1;
import 'generated/schema_v2.dart' as v2;

void main() {
  driftRuntimeOptions.dontWarnAboutMultipleDatabases = true;
  late SchemaVerifier verifier;

  setUpAll(() async {
    verifier = SchemaVerifier(GeneratedHelper());
    await initializeDateFormatting();
  });

  group('simple database migrations', () {
    // These simple tests verify all possible schema updates with a simple (no
    // data) migration. This is a quick way to ensure that written database
    // migrations properly alter the schema.
    const versions = GeneratedHelper.versions;
    for (final (i, fromVersion) in versions.indexed) {
      group('from $fromVersion', () {
        for (final toVersion in versions.skip(i + 1)) {
          test('to $toVersion', () async {
            final schema = await verifier.schemaAt(fromVersion);
            final db = Drift(schema.newConnection());
            await verifier.migrateAndValidate(db, toVersion);
            await db.close();
          });
        }
      });
    }
  });

  test('v31 migration backfills local timeline wall-clock times', () async {
    final schema = await verifier.schemaAt(31);
    schema.rawDatabase.execute(
      '''
      INSERT INTO local_asset_entity (id, name, type, created_at, updated_at)
      VALUES (?, ?, ?, ?, ?)
    ''',
      [
        'local-timezone-asset',
        'photo.jpg',
        1,
        '2024-01-01T22:30:00.000Z',
        '2024-01-01T22:30:00.000Z',
      ],
    );
    final db = Drift(schema.newConnection());

    await verifier.migrateAndValidate(db, 32);

    final row = await db
        .customSelect(
          'SELECT created_at, local_date_time FROM local_asset_entity WHERE id = ?',
          variables: [const Variable('local-timezone-asset')],
        )
        .getSingle();
    expect(row.read<String>('created_at'), '2024-01-01T22:30:00.000Z');
    expect(row.read<String?>('local_date_time'), isA<String>());
    await db.close();
  });
  for (final version in [32, 33, 34, 35]) {
    for (final upstream in [false, true]) {
      if (upstream && version == 35) {
        continue;
      }
      final source = upstream ? 'Immich' : 'Inhouse';
      test(
        'keeps the existing image when moving $source v$version to v36',
        () async {
          final schema = await verifier.schemaAt(upstream ? 31 : version);
          final raw = schema.rawDatabase;
          if (upstream) {
            raw.execute(
              'ALTER TABLE local_asset_entity ADD COLUMN previous_checksum TEXT NULL',
            );
            raw.execute('PRAGMA user_version = $version');
          }
          raw.execute('''
          INSERT INTO local_asset_entity (id, name, type, created_at, updated_at, checksum)
          VALUES ('kept', 'photo.jpg', 1, '2018-01-01T22:30:00.000Z', '2020-06-11T04:14:00.000Z', 'current')
        ''');
          final hasThumbnail = !upstream && version >= 34;
          if (hasThumbnail) {
            raw.execute("UPDATE local_asset_entity SET thumb_hash = 'preview'");
          }
          if (upstream || version == 35) {
            raw.execute(
              "UPDATE local_asset_entity SET previous_checksum = 'previous'",
            );
          }
          if (!upstream) {
            raw.execute(
              "UPDATE local_asset_entity SET local_date_time = '2018-01-02T03:30:00.000Z'",
            );
          }

          final db = Drift(schema.newConnection());
          addTearDown(db.close);
          await verifier.migrateAndValidate(db, 36);
          final row = await db.select(db.localAssetEntity).getSingle();
          expect(row.id, 'kept');
          expect(row.checksum, 'current');
          expect(row.createdAt, DateTime.utc(2018, 1, 1, 22, 30));
          expect(
            row.previousChecksum,
            upstream || version == 35 ? 'previous' : null,
          );
          expect(row.thumbHash, hasThumbnail ? 'preview' : null);
          expect(
            row.localDateTime,
            upstream ? isA<DateTime>() : DateTime.utc(2018, 1, 2, 3, 30),
          );
        },
      );
    }
  }
  group('v36 group_date backfill', () {
    Future<List<Bucket>> loadBuckets(Drift db) => TimelineRepository(
      db,
    ).main(const ['user-1'], GroupAssetsBy.day).bucketSource().first;

    test(
      'a created_at clamped by the datetime heal is grouped by the healed date',
      () async {
        final schema = await verifier.schemaAt(33);
        schema.rawDatabase.execute('''
          INSERT INTO local_album_entity (id, name, backup_selection) VALUES ('album-1', 'Camera', 0);
          INSERT INTO local_asset_entity (id, name, type, created_at, updated_at) VALUES ('garbage', 'g.jpg', 1, '+057780-01-01T00:00:00.000Z', '+057780-01-01T00:00:00.000Z'), ('good', 'ok.jpg', 1, '2026-07-24T10:00:00.000Z', '2026-07-24T10:00:00.000Z');
          INSERT INTO local_album_asset_entity (asset_id, album_id) VALUES ('garbage', 'album-1'), ('good', 'album-1');
        ''');

        final db = Drift(schema.newConnection());
        await verifier.migrateAndValidate(db, 36);
        await db.repairTimelineClocks();
        await backfillAssetGroupDates(db);

        final rows = await db.select(db.localAssetEntity).get();
        expect(rows.every((row) => row.groupDate != null), isTrue);
        final result = await loadBuckets(db);
        expect(result.map((b) => (b as TimeBucket).date.year), [9999, 2026]);
        await db.close();
      },
    );

    test(
      'a created_at heal before the backfill lands in the header day',
      () async {
        final schema = await verifier.schemaAt(33);
        schema.rawDatabase.execute('''
          INSERT INTO local_album_entity (id, name, backup_selection) VALUES ('album-1', 'Camera', 0);
          INSERT INTO local_asset_entity (id, name, type, created_at, updated_at) VALUES ('healed', 'h.jpg', 1, '2027-01-01T00:00:00.000Z', '2026-07-20T10:00:00.000Z');
          INSERT INTO local_album_asset_entity (asset_id, album_id) VALUES ('healed', 'album-1');
        ''');

        final db = Drift(schema.newConnection());
        await verifier.migrateAndValidate(db, 36);

        await db.customStatement(
          "UPDATE local_asset_entity SET created_at = updated_at WHERE julianday(created_at) > julianday(updated_at)",
        );
        await db.repairTimelineClocks();
        await backfillAssetGroupDates(db);

        expect(
          (await db.select(db.localAssetEntity).getSingle()).groupDate,
          '2026-07-20',
        );
        expect(
          (await loadBuckets(db)).single,
          TimeBucket(date: DateTime(2026, 7, 20), assetCount: 1),
        );
        await db.close();
      },
    );
  });
}
