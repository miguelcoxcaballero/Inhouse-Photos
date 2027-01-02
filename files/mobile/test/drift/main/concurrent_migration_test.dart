import 'dart:io';

import 'package:drift/drift.dart';
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/infrastructure/repositories/db.repository.dart';
import 'package:sqlite3/sqlite3.dart';
import 'package:sqlite3_connection_pool/sqlite3_connection_pool.dart';
import 'package:sqlite_async/sqlite_async.dart';

import 'generated/schema_v22.dart' as v22;

void main() {
  driftRuntimeOptions.dontWarnAboutMultipleDatabases = true;

  late Directory dir;
  late File file;

  setUp(() async {
    dir = await Directory.systemTemp.createTemp('immich_migration_test');
    file = File('${dir.path}/db.sqlite');

    final old = v22.DatabaseAtV22(NativeDatabase(file));
    await old.customStatement('PRAGMA journal_mode = WAL');
    await old.localAssetEntity.insertOne(
      v22.LocalAssetEntityCompanion.insert(id: 'asset', name: 'asset.mp4', type: 0, durationInSeconds: const .new(5)),
    );
    await old.close();
  });

  tearDown(() async => await dir.delete(recursive: true));

  Drift open() =>
      Drift(NativeDatabase.createInBackground(file, setup: (db) => db.execute('PRAGMA busy_timeout = 30000;')));

  test('two isolates migrating the same database concurrently both succeed', () async {
    final first = open();
    final second = open();
    addTearDown(() async {
      await first.close();
      await second.close();
    });

    // Migrations are executed lazily; The below forces both instances to run the migration concurrently
    await Future.wait([first.customSelect('SELECT 1').get(), second.customSelect('SELECT 1').get()]);

    for (final db in [first, second]) {
      final version = await db.customSelect('PRAGMA user_version').getSingle();
      expect(version.read<int>('user_version'), db.schemaVersion);
      final photo = await db.customSelect("SELECT id, name FROM local_asset_entity WHERE id = 'asset'").getSingle();
      expect(photo.read<String>('name'), 'asset.mp4');
      expect(await db.customSelect('PRAGMA foreign_key_check').get(), isEmpty);
    }
  });

  test('two callers can also create a fresh library at once', () async {
    file = File('${dir.path}/empty.sqlite');
    final first = open();
    final second = open();
    addTearDown(() async {
      await first.close();
      await second.close();
    });
    final results = await Future.wait([
      for (final db in [first, second]) db.customSelect('SELECT COUNT(*) AS n FROM local_asset_entity').getSingle(),
    ]);
    expect(results.map((row) => row.read<int>('n')), [0, 0]);
  });

  test('a busy writer can release the library before the migration starts', () async {
    final lock = sqlite3.open(file.path);
    lock.execute('BEGIN IMMEDIATE');
    final db = Drift(NativeDatabase.createInBackground(file, setup: (db) => db.execute('PRAGMA busy_timeout = 0')));
    addTearDown(db.close);
    final release = Future<void>.delayed(const Duration(milliseconds: 250), lock.close);
    final result = await db.customSelect('SELECT COUNT(*) AS n FROM local_asset_entity').getSingle();
    await release;
    expect(result.read<int>('n'), 1);
  });

  test('the gallery and a backup can migrate through the shared SQLite pool', () async {
    Future<Drift> openInPool() async {
      final connection = SqliteDatabase.withFactory(
        ImmichSqliteOpenFactory(
          path: file.path,
          sqliteOptions: const SqliteOptions(
            journalMode: SqliteJournalMode.wal,
            synchronous: SqliteSynchronous.normal,
            lockTimeout: Duration(seconds: 30),
          ),
        ),
      );
      addTearDown(connection.close);
      await connection.initialize();
      final updates = SqliteConnectionPool.open(
        name: file.path,
        openConnections: () => throw StateError('Expected an initialized connection pool'),
      );
      final db = Drift.sqlite(connection, updates);
      addTearDown(db.close);
      return db;
    }

    final gallery = await openInPool();
    final backup = await openInPool();
    final names = await Future.wait([
      for (final db in [gallery, backup])
        db
            .customSelect("SELECT name FROM local_asset_entity WHERE id = 'asset'")
            .map((row) => row.read<String>('name'))
            .getSingle(),
    ]);
    expect(names, ['asset.mp4', 'asset.mp4']);
  });

  test('an app downgrade never relabels a newer library as an older schema', () async {
    final raw = sqlite3.open(file.path);
    addTearDown(raw.close);
    raw.execute('PRAGMA user_version = 9999');
    final db = open();
    addTearDown(db.close);
    await expectLater(
      db.customSelect('SELECT 1').get(),
      throwsA(predicate((error) => error.toString().contains('Cannot downgrade the library'))),
    );
    expect(raw.userVersion, 9999);
    expect(raw.select('SELECT name FROM local_asset_entity').single['name'], 'asset.mp4');
  });
}
