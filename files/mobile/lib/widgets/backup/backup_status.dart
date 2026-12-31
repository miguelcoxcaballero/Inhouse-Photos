import 'package:flutter/material.dart';
import 'package:immich_mobile/extensions/translate_extensions.dart';
import 'package:immich_mobile/providers/backup/drift_backup.provider.dart';

enum BackupCloudState { off, idle, syncing, uploading, done, error }

/// Only an accounted-for set of photos can be shown with a check mark.
/// An empty upload queue can also mean waiting for Wi-Fi, startup, or an error.
typedef BackupStatus = ({BackupCloudState state, int active});

BackupStatus backupStatus(DriftBackupState backup, {required bool enabled}) {
  final failed = backup.errorCount;
  final active = backup.uploadItems.length - failed;
  final state = switch (null) {
    _ when backup.error == BackupError.syncFailed => BackupCloudState.error,
    _ when !enabled => BackupCloudState.off,
    _ when active > 0 => BackupCloudState.uploading,
    _ when failed > 0 => BackupCloudState.error,
    _ when backup.isSyncing || backup.processingCount > 0 || backup.iCloudDownloadProgress.isNotEmpty =>
      BackupCloudState.syncing,
    _ when backup.totalCount > 0 && backup.backupCount >= backup.totalCount && backup.remainderCount == 0 =>
      BackupCloudState.done,
    _ => BackupCloudState.idle,
  };
  return (state: state, active: active);
}

extension BackupLabel on BackupStatus {
  String label(BuildContext context) => switch (state) {
    BackupCloudState.off => 'backup_hero_off'.t(context: context),
    BackupCloudState.idle => 'backup_hero_waiting'.t(context: context),
    BackupCloudState.syncing => 'backup_hero_syncing'.t(context: context),
    BackupCloudState.uploading => 'backup_hero_uploading'.t(context: context, args: {'count': active}),
    BackupCloudState.done => 'backup_hero_done'.t(context: context),
    BackupCloudState.error => 'backup_hero_sync_failed'.t(context: context),
  };
}
