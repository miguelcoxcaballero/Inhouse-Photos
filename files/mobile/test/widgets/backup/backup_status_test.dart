import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/user.model.dart';
import 'package:immich_mobile/providers/backup/drift_backup.provider.dart';
import 'package:immich_mobile/widgets/backup/backup_status.dart';
import 'package:immich_mobile/widgets/common/user_circle_avatar.dart';

void main() {
  const copied = DriftBackupState(
    totalCount: 25,
    backupCount: 25,
    remainderCount: 0,
    processingCount: 0,
    isSyncing: false,
    uploadItems: {},
  );
  const file = DriftUploadStatus(
    taskId: '1',
    filename: 'photo.jpg',
    preparationProgress: 0,
    progress: .3,
    originalFileSize: 100,
    fileSize: 100,
    networkSpeedAsString: '',
  );

  test('a check mark needs confirmed coverage, not just an empty upload queue', () {
    expect(backupStatus(copied, enabled: true).state, BackupCloudState.done);
    expect(backupStatus(copied, enabled: false).state, BackupCloudState.off);
    for (final backup in [
      copied.copyWith(totalCount: 0, backupCount: 0),
      copied.copyWith(backupCount: 24),
      copied.copyWith(backupCount: 24, remainderCount: 1),
    ]) {
      expect(backupStatus(backup, enabled: true).state, BackupCloudState.idle);
    }
  });

  test('processing, retrieval and sync are still in progress', () {
    for (final backup in [
      copied.copyWith(processingCount: 1),
      copied.copyWith(iCloudDownloadProgress: {'id': .9}),
      copied.copyWith(isSyncing: true),
    ]) {
      expect(backupStatus(backup, enabled: true).state, BackupCloudState.syncing);
    }
  });

  test('an individual failed photo or a sync error prevents a success indication', () {
    final failed = file.copyWith(isFailed: true);
    expect(backupStatus(copied.copyWith(error: BackupError.syncFailed), enabled: true).state, BackupCloudState.error);
    expect(backupStatus(copied.copyWith(uploadItems: {'1': failed}), enabled: true).state, BackupCloudState.error);
    final busy = copied.copyWith(uploadItems: {'1': failed, '2': file});
    expect(backupStatus(busy, enabled: true), (state: BackupCloudState.uploading, active: 1));
  });

  testWidgets('the profile avatar handles empty names and complete Unicode characters', (tester) async {
    for (final name in ['', '   ', '  ángela', '👩🏽‍🚀 Marta']) {
      final user = UserDto(id: 'one', email: 'example@example.org', name: name, profileChangedAt: DateTime(2026));
      await tester.pumpWidget(
        ProviderScope(
          child: MaterialApp(
            home: Scaffold(body: UserCircleAvatar(user: user)),
          ),
        ),
      );
      if (name.trim().isEmpty) {
        expect(find.byIcon(Icons.person_outline_rounded), findsOneWidget);
      } else {
        expect(find.text(name.startsWith(' ') ? 'Á' : '👩🏽‍🚀'), findsOneWidget);
      }
      expect(tester.takeException(), isNull);
    }
  });
}
