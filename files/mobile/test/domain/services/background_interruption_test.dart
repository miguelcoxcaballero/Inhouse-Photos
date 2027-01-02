import 'dart:async';

import 'package:drift/drift.dart' as drift;
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/settings_key.dart';
import 'package:immich_mobile/domain/services/background_worker.service.dart';
import 'package:immich_mobile/domain/services/hash.service.dart';
import 'package:immich_mobile/domain/services/local_sync.service.dart';
import 'package:immich_mobile/domain/services/log.service.dart';
import 'package:immich_mobile/domain/services/store.service.dart';
import 'package:immich_mobile/domain/services/sync_stream.service.dart';
import 'package:immich_mobile/infrastructure/repositories/db.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/log.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/logger_db.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/store.repository.dart';
import 'package:immich_mobile/providers/infrastructure/platform.provider.dart';
import 'package:immich_mobile/providers/infrastructure/sync.provider.dart';
import 'package:immich_mobile/providers/user.provider.dart';
import 'package:immich_mobile/services/foreground_upload.service.dart';
import 'package:mocktail/mocktail.dart';

import '../../fixtures/user.stub.dart';
import '../../service.mocks.dart';

class _LocalSync extends Mock implements LocalSyncService {}

class _RemoteSync extends Mock implements SyncStreamService {}

class _Hashes extends Mock implements HashService {}

class _Library extends Drift {
  _Library() : super(drift.DatabaseConnection(NativeDatabase.memory(), closeStreamsSynchronously: true));
  int closes = 0;
  @override
  Future<void> close() {
    closes++;
    return super.close();
  }
}

class _Logs extends DriftLogger {
  _Logs() : super.fromExecutor(NativeDatabase.memory());
  int closes = 0;
  @override
  Future<void> close() {
    closes++;
    return super.close();
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  test('a failed transfer and a lost platform channel still release both databases once', () async {
    final library = _Library();
    final logs = _Logs();
    final settings = await SettingsRepository.ensureInitialized(library);
    await settings.write(SettingsKey.backupEnabled, true);
    await StoreService.init(storeRepository: DriftStoreRepository(library), listenUpdates: false);
    await LogService.init(logRepository: LogRepository(logs), settingsRepository: settings, shouldBuffer: false);

    final local = _LocalSync();
    final remote = _RemoteSync();
    final hashes = _Hashes();
    final users = MockUserService();
    final api = MockNativeSyncApi();
    final uploads = MockForegroundUploadService();
    registerFallbackValue(Completer<void>());
    when(() => local.sync()).thenAnswer((_) async {});
    when(() => remote.sync()).thenAnswer((_) async => true);
    when(() => hashes.hashAssets()).thenAnswer((_) async {});
    when(() => users.tryGetMyUser()).thenReturn(UserStub.admin);
    when(() => users.watchMyUser()).thenAnswer((_) => const Stream.empty());
    when(() => api.cancelHashing()).thenAnswer((_) async => throw StateError('channel lost'));
    when(
      () => uploads.uploadCandidates(UserStub.admin.id, any()),
    ).thenAnswer((_) async => throw StateError('connection lost'));

    final worker = BackgroundWorkerBgService(
      drift: library,
      driftLogger: logs,
      overrides: [
        nativeSyncApiProvider.overrideWithValue(api),
        localSyncServiceProvider.overrideWithValue(local),
        syncStreamServiceProvider.overrideWithValue(remote),
        hashServiceProvider.overrideWithValue(hashes),
        currentUserProvider.overrideWith((ref) => CurrentUserProvider(users)),
        foregroundUploadServiceProvider.overrideWithValue(uploads),
      ],
    );
    await worker.onAndroidUpload(null).timeout(const Duration(seconds: 5));
    await worker.cancel();
    verify(() => uploads.uploadCandidates(UserStub.admin.id, any())).called(1);
    verify(() => api.cancelHashing()).called(1);
    expect(library.closes, 1);
    expect(logs.closes, 1);
  });
}
