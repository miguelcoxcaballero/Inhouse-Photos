import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/providers/backup/drift_backup.provider.dart';
import 'package:immich_mobile/services/background_upload.service.dart';
import 'package:immich_mobile/services/foreground_upload.service.dart';
import 'package:immich_mobile/utils/upload_speed_calculator.dart';
import 'package:mocktail/mocktail.dart';

import '../../infrastructure/repository.mock.dart';
import '../../service.mocks.dart' show MockForegroundUploadService;

class _Background extends Mock implements BackgroundUploadService {}

void main() {
  setUpAll(() {
    registerFallbackValue(Completer<void>());
    registerFallbackValue(const UploadCallbacks());
  });

  late DriftBackupNotifier backup;
  late MockForegroundUploadService service;
  late List<UploadCallbacks> runs;

  setUp(() {
    service = MockForegroundUploadService();
    final local = MockLocalAssetRepository();
    when(() => local.getById(any())).thenAnswer((_) async => null);
    backup = DriftBackupNotifier(
      service,
      _Background(),
      UploadSpeedManager(),
      local,
      MockRemoteAssetRepository(),
      MockSettingsRepository(),
    );
    runs = [];
    when(() => service.getBackupCounts('owner')).thenAnswer((_) async => (total: 15, remainder: 5, processing: 0));
    when(() => service.uploadCandidates('owner', any(), callbacks: any(named: 'callbacks'))).thenAnswer((call) async {
      runs.add(call.namedArguments[#callbacks] as UploadCallbacks);
    });
    addTearDown(() {
      if (backup.mounted) {
        backup.dispose();
      }
    });
  });

  test('automatic backup starts from the library even when the status screen was never opened', () async {
    await backup.startForegroundBackup('owner');
    await runs.single.onSuccess!('A', 'remote-A');
    expect(backup.state.totalCount, 15);
    expect(backup.state.backupCount, 11);
    expect(backup.state.remainderCount, 4);
  });

  test('a repeated acknowledgement cannot mark a different photo as saved', () async {
    await backup.getBackupStatus('owner');
    await backup.startForegroundBackup('owner');
    for (var i = 0; i < 7; i++) {
      await runs.single.onSuccess!('A', 'remote-A');
    }
    expect(backup.state.backupCount, 11);
    expect(backup.state.remainderCount, 4);
  });

  test('pause then resume counts the new pass and ignores stale completions', () async {
    await backup.startForegroundBackup('owner');
    final previous = runs.single;
    await previous.onSuccess!('A', 'remote-A');
    backup.stopForegroundBackup();
    when(() => service.getBackupCounts('owner')).thenAnswer((_) async => (total: 15, remainder: 1, processing: 0));
    await backup.startForegroundBackup('owner');
    await previous.onSuccess!('B', 'remote-B');
    expect(backup.state.backupCount, 14);
    await runs.last.onSuccess!('C', 'remote-C');
    expect(backup.state.remainderCount, 0);
    expect(backup.state.backupCount, 15);
  });

  test('stopping while the count loads never starts a transfer', () async {
    final gate = Completer<({int total, int remainder, int processing})>();
    when(() => service.getBackupCounts('owner')).thenAnswer((_) => gate.future);
    final run = backup.startForegroundBackup('owner');
    backup.stopForegroundBackup();
    gate.complete((total: 1, remainder: 1, processing: 0));
    await run;
    expect(runs, isEmpty);
  });

  test('a refresh that started before an acknowledgement cannot undo progress', () async {
    await backup.getBackupStatus('owner');
    await backup.startForegroundBackup('owner');
    final delayed = Completer<({int total, int remainder, int processing})>();
    when(() => service.getBackupCounts('owner')).thenAnswer((_) => delayed.future);
    final refresh = backup.getBackupStatus('owner');
    await runs.single.onSuccess!('A', 'remote-A');
    delayed.complete((total: 15, remainder: 5, processing: 0));
    await refresh;
    expect(backup.state.remainderCount, 4);
    expect(backup.state.backupCount, 11);
  });

  test('resuming while a cancelled pass drains starts exactly one new upload', () async {
    final query = Completer<({int total, int remainder, int processing})>();
    var reads = 0;
    when(() => service.getBackupCounts('owner')).thenAnswer((_) async {
      if (++reads == 1) {
        return query.future;
      }
      return (total: 15, remainder: 2, processing: 0);
    });
    final first = backup.startForegroundBackup('owner');
    backup.stopForegroundBackup();
    final resumed = backup.startForegroundBackup('owner');
    final repeatedResume = backup.startForegroundBackup('owner');
    query.complete((total: 1, remainder: 1, processing: 0));
    await Future.wait([first, resumed, repeatedResume]);
    expect(reads, 2);
    expect(runs, hasLength(1));
    expect(backup.state.totalCount, 15);
    expect(backup.state.remainderCount, 2);
  });

  test('only one count query is needed when the status screen opens during startup', () async {
    final gate = Completer<({int total, int remainder, int processing})>();
    when(() => service.getBackupCounts('owner')).thenAnswer((_) => gate.future);
    final automatic = backup.startForegroundBackup('owner');
    final status = backup.getBackupStatus('owner');
    gate.complete((total: 100, remainder: 10, processing: 3));
    await Future.wait([automatic, status]);
    verify(() => service.getBackupCounts('owner')).called(1);
    expect(backup.state.backupCount, 90);
    expect(backup.state.processingCount, 3);
    expect(runs, hasLength(1));
  });

  test('late events after disposal can no longer touch the old account', () async {
    await backup.startForegroundBackup('owner');
    final late = runs.single;
    backup.dispose();
    late.onICloudProgress!('A', 1);
    late.onProgress!('A', 'A.jpg', 10, 10);
    late.onServerCompressionExpected!('A', 'A.jpg', 10);
    await late.onSuccess!('A', 'remote-A');
    late.onError!('A', 'offline');
  });
}
