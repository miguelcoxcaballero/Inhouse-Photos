import 'dart:async';

import 'package:collection/collection.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/constants/constants.dart';
import 'package:immich_mobile/domain/models/album/local_album.model.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/models/events.model.dart';
import 'package:immich_mobile/domain/models/settings_key.dart';
import 'package:immich_mobile/domain/utils/event_stream.dart';
import 'package:immich_mobile/extensions/platform_extensions.dart';
import 'package:immich_mobile/extensions/translate_extensions.dart';
import 'package:immich_mobile/infrastructure/repositories/local_asset.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/remote_asset.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/providers/infrastructure/asset.provider.dart';
import 'package:immich_mobile/providers/user.provider.dart';
import 'package:immich_mobile/services/background_upload.service.dart';
import 'package:immich_mobile/services/foreground_upload.service.dart';
import 'package:immich_mobile/utils/upload_speed_calculator.dart';
import 'package:logging/logging.dart';

class EnqueueStatus {
  final int enqueueCount;
  final int totalCount;

  const EnqueueStatus({required this.enqueueCount, required this.totalCount});

  EnqueueStatus copyWith({int? enqueueCount, int? totalCount}) {
    return EnqueueStatus(enqueueCount: enqueueCount ?? this.enqueueCount, totalCount: totalCount ?? this.totalCount);
  }

  @override
  String toString() => 'EnqueueStatus(enqueueCount: $enqueueCount, totalCount: $totalCount)';
}

class UploadStatus {
  final String taskId;
  final String filename;
  final double preparationProgress;
  final double progress;
  final int originalFileSize;
  final int fileSize;
  final String networkSpeedAsString;
  final bool uploadStarted;
  final bool compressionExpected;
  final String compressionState;
  final bool? isFailed;
  final String? error;

  const UploadStatus({
    required this.taskId,
    required this.filename,
    required this.preparationProgress,
    required this.progress,
    required this.originalFileSize,
    required this.fileSize,
    required this.networkSpeedAsString,
    this.uploadStarted = false,
    this.compressionExpected = false,
    this.compressionState = 'none',
    this.isFailed,
    this.error,
  });

  bool get isQueued => isFailed != true && compressionExpected && !uploadStarted && progress < 0.999;

  bool get isActivelyUploading => isFailed != true && !isQueued && progress < 0.999;

  bool get isCloudProcessing =>
      isFailed != true && progress >= 0.999 && compressionExpected && preparationProgress < 0.999;

  UploadStatus copyWith({
    String? taskId,
    String? filename,
    double? preparationProgress,
    double? progress,
    int? originalFileSize,
    int? fileSize,
    String? networkSpeedAsString,
    bool? uploadStarted,
    bool? compressionExpected,
    String? compressionState,
    bool? isFailed,
    String? error,
  }) {
    return UploadStatus(
      taskId: taskId ?? this.taskId,
      filename: filename ?? this.filename,
      preparationProgress: preparationProgress ?? this.preparationProgress,
      progress: progress ?? this.progress,
      originalFileSize: originalFileSize ?? this.originalFileSize,
      fileSize: fileSize ?? this.fileSize,
      networkSpeedAsString: networkSpeedAsString ?? this.networkSpeedAsString,
      uploadStarted: uploadStarted ?? this.uploadStarted,
      compressionExpected: compressionExpected ?? this.compressionExpected,
      compressionState: compressionState ?? this.compressionState,
      isFailed: isFailed ?? this.isFailed,
      error: error ?? this.error,
    );
  }

  @override
  String toString() {
    return 'UploadStatus(taskId: $taskId, filename: $filename, preparationProgress: $preparationProgress, progress: $progress, originalFileSize: $originalFileSize, fileSize: $fileSize, networkSpeedAsString: $networkSpeedAsString, uploadStarted: $uploadStarted, compressionExpected: $compressionExpected, compressionState: $compressionState, isFailed: $isFailed, error: $error)';
  }

  @override
  bool operator ==(covariant UploadStatus other) {
    if (identical(this, other)) {
      return true;
    }

    return other.taskId == taskId &&
        other.filename == filename &&
        other.preparationProgress == preparationProgress &&
        other.progress == progress &&
        other.originalFileSize == originalFileSize &&
        other.fileSize == fileSize &&
        other.networkSpeedAsString == networkSpeedAsString &&
        other.uploadStarted == uploadStarted &&
        other.compressionExpected == compressionExpected &&
        other.compressionState == compressionState &&
        other.isFailed == isFailed &&
        other.error == error;
  }

  @override
  int get hashCode {
    return taskId.hashCode ^
        filename.hashCode ^
        preparationProgress.hashCode ^
        progress.hashCode ^
        originalFileSize.hashCode ^
        fileSize.hashCode ^
        networkSpeedAsString.hashCode ^
        uploadStarted.hashCode ^
        compressionExpected.hashCode ^
        compressionState.hashCode ^
        isFailed.hashCode ^
        error.hashCode;
  }
}

enum BackupError { none, syncFailed }

class BackupState {
  final int totalCount;
  final int backupCount;
  final int remainderCount;
  final int processingCount;

  final bool isSyncing;
  final BackupError error;

  final Map<String, UploadStatus> uploadItems;

  final Map<String, double> iCloudDownloadProgress;

  const BackupState({
    required this.totalCount,
    required this.backupCount,
    required this.remainderCount,
    required this.processingCount,
    required this.isSyncing,
    this.error = BackupError.none,
    required this.uploadItems,
    this.iCloudDownloadProgress = const {},
  });

  BackupState copyWith({
    int? totalCount,
    int? backupCount,
    int? remainderCount,
    int? processingCount,
    bool? isSyncing,
    BackupError? error,
    Map<String, UploadStatus>? uploadItems,
    Map<String, double>? iCloudDownloadProgress,
  }) {
    return BackupState(
      totalCount: totalCount ?? this.totalCount,
      backupCount: backupCount ?? this.backupCount,
      remainderCount: remainderCount ?? this.remainderCount,
      processingCount: processingCount ?? this.processingCount,
      isSyncing: isSyncing ?? this.isSyncing,
      error: error ?? this.error,
      uploadItems: uploadItems ?? this.uploadItems,
      iCloudDownloadProgress: iCloudDownloadProgress ?? this.iCloudDownloadProgress,
    );
  }

  int get errorCount => uploadItems.values.where((item) => item.isFailed == true).length;

  @override
  String toString() {
    return 'BackupState(totalCount: $totalCount, backupCount: $backupCount, remainderCount: $remainderCount, processingCount: $processingCount, isSyncing: $isSyncing, error: $error, uploadItems: $uploadItems, iCloudDownloadProgress: $iCloudDownloadProgress)';
  }

  @override
  bool operator ==(covariant BackupState other) {
    if (identical(this, other)) {
      return true;
    }
    final mapEquals = const DeepCollectionEquality().equals;

    return other.totalCount == totalCount &&
        other.backupCount == backupCount &&
        other.remainderCount == remainderCount &&
        other.processingCount == processingCount &&
        other.isSyncing == isSyncing &&
        other.error == error &&
        mapEquals(other.iCloudDownloadProgress, iCloudDownloadProgress) &&
        mapEquals(other.uploadItems, uploadItems);
  }

  @override
  int get hashCode {
    return totalCount.hashCode ^
        backupCount.hashCode ^
        remainderCount.hashCode ^
        processingCount.hashCode ^
        isSyncing.hashCode ^
        error.hashCode ^
        uploadItems.hashCode ^
        iCloudDownloadProgress.hashCode;
  }
}

final backupProvider = StateNotifierProvider<BackupNotifier, BackupState>((ref) {
  return BackupNotifier(
    ref.watch(foregroundUploadServiceProvider),
    ref.watch(backgroundUploadServiceProvider),
    UploadSpeedManager(),
    ref.watch(localAssetRepository),
    ref.watch(remoteAssetRepositoryProvider),
    SettingsRepository.instance,
  );
});

class BackupNotifier extends StateNotifier<BackupState> {
  BackupNotifier(
    this._foregroundUploadService,
    this._backgroundUploadService,
    this._uploadSpeedManager,
    this._localAssetRepository,
    this._remoteAssetRepository,
    this._settingsRepository,
  ) : super(
        const BackupState(
          totalCount: 0,
          backupCount: 0,
          remainderCount: 0,
          processingCount: 0,
          isSyncing: false,
          uploadItems: {},
          error: BackupError.none,
        ),
      ) {
    _compressionSubscription = EventStream.shared.listen<ServerCompressionProgressEvent>(
      _handleServerCompressionProgress,
    );
  }

  final ForegroundUploadService _foregroundUploadService;
  final BackgroundUploadService _backgroundUploadService;
  final UploadSpeedManager _uploadSpeedManager;
  double? get currentUploadBytesPerSecond => _uploadSpeedManager.aggregateBytesPerSecond;
  final LocalAssetRepository _localAssetRepository;
  final RemoteAssetRepository _remoteAssetRepository;
  final SettingsRepository _settingsRepository;
  Completer<void>? _cancelToken;
  Future<void>? _activeForegroundBackup;
  String? _nextBackupUser;
  int _pass = 0;
  String? _countUser;
  Future<void>? _pendingCountRead;
  late final StreamSubscription<ServerCompressionProgressEvent> _compressionSubscription;
  final Map<String, String> _remoteToLocalAssetIds = {};
  final Map<String, ServerCompressionProgressEvent> _pendingCompressionEvents = {};
  // Only recent server processing is shown on the phone; the durable backlog
  // lives on the server and may contain the entire library.
  static const _maximumTrackedServerAssets = 128;
  final Map<String, Timer> _uploadItemRemovalTimers = {};
  Future<void> _storageStatsWrite = Future.value();
  bool _failureNotificationSent = false;

  /// Transfer progress is buffered rather than written straight to state.
  ///
  /// Each transfer reports at most every 400ms, but with two dozen of them in
  /// flight that is still around sixty state writes a second, and every write
  /// copied the whole upload map and rebuilt each listener. Coalescing them
  /// into one write per [_progressFlushInterval] leaves the reported numbers
  /// identical while removing almost all of that work. Anything that is not a
  /// progress tick - a success, a failure, a stage change - flushes first so
  /// ordering is never observable.
  static const Duration _progressFlushInterval = Duration(milliseconds: 350);
  final Map<String, UploadStatus> _pendingProgress = {};
  Timer? _progressFlushTimer;

  final _logger = Logger("BackupNotifier");

  @override
  void dispose() {
    _endPass();
    _progressFlushTimer?.cancel();
    _progressFlushTimer = null;
    _pendingProgress.clear();
    _clearUploadItemRemovalTimers();
    unawaited(_compressionSubscription.cancel());
    super.dispose();
  }

  void _scheduleProgressFlush() {
    _progressFlushTimer ??= Timer(_progressFlushInterval, _flushPendingProgress);
  }

  void _flushPendingProgress() {
    _progressFlushTimer?.cancel();
    _progressFlushTimer = null;
    if (_pendingProgress.isEmpty || !mounted) {
      _pendingProgress.clear();
      return;
    }
    final merged = {...state.uploadItems, ..._pendingProgress};
    _pendingProgress.clear();
    state = state.copyWith(uploadItems: merged);
  }

  /// The item as the UI will see it, including a progress tick not yet flushed.
  UploadStatus? _currentUploadItem(String localAssetId) =>
      _pendingProgress[localAssetId] ?? state.uploadItems[localAssetId];

  /// Remove upload item from state
  void _removeUploadItem(String taskId) {
    if (!mounted) {
      _logger.warning("Skip _removeUploadItem: notifier disposed");
      return;
    }
    _pendingProgress.remove(taskId);
    _uploadItemRemovalTimers.remove(taskId)?.cancel();
    _remoteToLocalAssetIds.removeWhere((_, localId) => localId == taskId);
    if (state.uploadItems.containsKey(taskId)) {
      final updatedItems = Map<String, UploadStatus>.from(state.uploadItems);
      updatedItems.remove(taskId);
      state = state.copyWith(uploadItems: updatedItems);
    }
  }

  Future<void> getBackupStatus(String userId) {
    if (!mounted) {
      return Future.value();
    }
    final pending = _pendingCountRead;
    if (pending != null && _countUser == userId) {
      return pending;
    }

    _countUser = userId;
    late final Future<void> read;
    read = _foregroundUploadService
        .getBackupCounts(userId)
        .then((counts) {
          // A newer pass or a server acknowledgement supersedes an older query.
          if (!mounted || !identical(read, _pendingCountRead)) {
            return;
          }
          state = state.copyWith(
            totalCount: counts.total,
            backupCount: counts.total - counts.remainder,
            remainderCount: counts.remainder,
            processingCount: counts.processing,
          );
        })
        .whenComplete(() {
          if (identical(read, _pendingCountRead)) {
            _pendingCountRead = null;
          }
        });
    return _pendingCountRead = read;
  }

  void updateError(BackupError error) {
    if (!mounted) {
      _logger.warning("Skip updateError: notifier disposed");
      return;
    }
    state = state.copyWith(error: error);
    if (error != BackupError.none) {
      unawaited(_showBackupHealthNotification());
    }
  }

  void updateSyncing(bool isSyncing) {
    state = state.copyWith(isSyncing: isSyncing);
  }

  Future<void> startForegroundBackup(String userId) {
    if (!mounted) {
      return Future.value();
    }
    final active = _activeForegroundBackup;
    if (active != null) {
      // Stop clears this request. A later resume while cancellation drains
      // must still start a fresh pass without running two worker pools.
      _nextBackupUser = userId;
      return active;
    }

    final cancel = Completer<void>();
    _cancelToken = cancel;
    final pass = ++_pass;
    late final Future<void> backup;
    backup = _runForegroundBackup(userId, cancel, pass).whenComplete(() async {
      if (!identical(_activeForegroundBackup, backup)) {
        return;
      }
      _activeForegroundBackup = null;
      _cancelToken = null;
      final next = _nextBackupUser;
      _nextBackupUser = null;
      if (next != null && mounted) {
        await startForegroundBackup(next);
      }
    });
    _activeForegroundBackup = backup;
    return backup;
  }

  Future<void> _runForegroundBackup(String userId, Completer<void> cancel, int pass) async {
    bool active() => mounted && pass == _pass && !cancel.isCompleted;
    try {
      // iOS uses the same temporary files for both queues. Finish the
      // background handoff before a new foreground pass uses that directory.
      if (CurrentPlatform.isIOS) {
        await _backgroundUploadService.cancel();
        if (!active()) {
          return;
        }
      }
      // Automatic startup does not go through the backup status page.
      await getBackupStatus(userId);
      if (!active()) {
        return;
      }
      state = state.copyWith(error: BackupError.none);
      final recorded = <String>{};
      await _foregroundUploadService.uploadCandidates(
        userId,
        cancel,
        callbacks: UploadCallbacks(
          onProgress: (id, name, bytes, total) {
            if (active()) {
              _handleForegroundBackupProgress(id, name, bytes, total);
            }
          },
          onServerCompressionExpected: (id, name, bytes) {
            if (active()) {
              _handleServerCompressionExpected(id, name, bytes);
            }
          },
          onSuccess: (localId, remoteId) async {
            if (active() && recorded.add(localId)) {
              await _handleForegroundBackupSuccess(userId, localId, remoteId, pass);
            }
          },
          onError: (id, message) {
            if (active()) {
              _handleForegroundBackupError(id, message);
            }
          },
          onICloudProgress: (id, progress) {
            if (active()) {
              _handleICloudProgress(id, progress);
            }
          },
        ),
      );
    } catch (error, stack) {
      if (active()) {
        _logger.warning('Unable to complete automatic backup', error, stack);
        updateError(BackupError.syncFailed);
      }
    }
  }

  Future<void> retryFailedUploads(String userId) {
    _flushPendingProgress();
    final retainedItems = Map<String, UploadStatus>.fromEntries(
      state.uploadItems.entries.where((entry) => entry.value.isFailed != true),
    );
    state = state.copyWith(error: BackupError.none, uploadItems: retainedItems);
    _failureNotificationSent = false;
    return startForegroundBackup(userId);
  }

  void stopForegroundBackup({String? reason}) {
    if (reason != null) {
      _logger.info("Stopping foreground backup: $reason");
    }
    _endPass();
    if (!mounted) {
      return;
    }
    _uploadSpeedManager.clear();
    _remoteToLocalAssetIds.clear();
    _pendingCompressionEvents.clear();
    _clearUploadItemRemovalTimers();
    _progressFlushTimer?.cancel();
    _progressFlushTimer = null;
    _pendingProgress.clear();
    state = state.copyWith(uploadItems: {}, iCloudDownloadProgress: {});
  }

  void _endPass() {
    _pass++;
    _pendingCountRead = null;
    _nextBackupUser = null;
    final cancel = _cancelToken;
    if (cancel != null && !cancel.isCompleted) {
      cancel.complete();
    }
  }

  void _handleICloudProgress(String localAssetId, double progress) {
    state = state.copyWith(iCloudDownloadProgress: {...state.iCloudDownloadProgress, localAssetId: progress});

    if (progress >= 1.0) {
      final pass = _pass;
      Future<void>.delayed(const Duration(milliseconds: 250), () {
        if (!mounted || pass != _pass) {
          return;
        }
        final updatedProgress = Map<String, double>.from(state.iCloudDownloadProgress);
        updatedProgress.remove(localAssetId);
        state = state.copyWith(iCloudDownloadProgress: updatedProgress);
      });
    }
  }

  void _handleForegroundBackupProgress(String localAssetId, String filename, int bytes, int totalBytes) {
    if (_cancelToken == null || _cancelToken!.isCompleted) {
      return;
    }

    final progress = totalBytes > 0 ? bytes / totalBytes : 0.0;
    final networkSpeedAsString = _uploadSpeedManager.updateProgress(localAssetId, bytes, totalBytes);
    final currentItem = _currentUploadItem(localAssetId);
    _pendingProgress[localAssetId] =
        currentItem?.copyWith(
          filename: filename,
          progress: progress,
          uploadStarted: true,
          fileSize: currentItem.compressionExpected ? currentItem.fileSize : totalBytes,
          networkSpeedAsString: networkSpeedAsString,
        ) ??
        UploadStatus(
          taskId: localAssetId,
          filename: filename,
          preparationProgress: 1,
          progress: progress,
          uploadStarted: true,
          originalFileSize: totalBytes,
          fileSize: totalBytes,
          networkSpeedAsString: networkSpeedAsString,
        );
    _scheduleProgressFlush();
  }

  void _handleServerCompressionExpected(String localAssetId, String filename, int originalBytes) {
    if (_cancelToken == null || _cancelToken!.isCompleted) {
      return;
    }

    _flushPendingProgress();
    final currentItem = state.uploadItems[localAssetId];
    final item =
        currentItem?.copyWith(
          filename: filename,
          preparationProgress: 0,
          originalFileSize: originalBytes,
          fileSize: 0,
          compressionExpected: true,
          compressionState: 'waiting',
        ) ??
        UploadStatus(
          taskId: localAssetId,
          filename: filename,
          preparationProgress: 0,
          progress: 0,
          originalFileSize: originalBytes,
          fileSize: 0,
          networkSpeedAsString: '',
          compressionExpected: true,
          compressionState: 'waiting',
        );
    state = state.copyWith(uploadItems: {...state.uploadItems, localAssetId: item});
  }

  Future<void> _handleForegroundBackupSuccess(
    String userId,
    String localAssetId,
    String remoteAssetId,
    int pass,
  ) async {
    // Count each confirmed device asset at most once per pass, even if a
    // retry returns a duplicate or the count query and transfer cross.
    _pendingCountRead = null;
    if (state.remainderCount > 0) {
      state = state.copyWith(backupCount: state.backupCount + 1, remainderCount: state.remainderCount - 1);
    }
    _flushPendingProgress();
    _remoteToLocalAssetIds[remoteAssetId] = localAssetId;
    while (_remoteToLocalAssetIds.length > _maximumTrackedServerAssets) {
      _removeUploadItem(_remoteToLocalAssetIds.values.first);
    }
    final receivedItem = state.uploadItems[localAssetId];
    if (receivedItem != null) {
      state = state.copyWith(
        uploadItems: {
          ...state.uploadItems,
          localAssetId: receivedItem.copyWith(
            progress: 1,
            uploadStarted: true,
            networkSpeedAsString: '',
            compressionState: receivedItem.compressionState == 'waiting' ? 'queued' : receivedItem.compressionState,
          ),
        },
      );
    }
    final pendingCompression = _pendingCompressionEvents.remove(remoteAssetId);
    if (pendingCompression != null) {
      _handleServerCompressionProgress(pendingCompression);
    }

    try {
      final source = await _localAssetRepository.getById(localAssetId);
      if (source == null) {
        _logger.warning('Uploaded local asset $localAssetId is no longer in the device database');
      } else {
        await _remoteAssetRepository.registerCompletedUpload(remoteId: remoteAssetId, ownerId: userId, source: source);
      }
    } catch (error, stackTrace) {
      // The upload itself succeeded. A later server sync can still reconcile
      // the asset, so never turn this local UI update into an upload failure.
      _logger.warning('Unable to register completed upload $remoteAssetId locally', error, stackTrace);
    }

    if (!mounted || pass != _pass) {
      return;
    }
    _uploadSpeedManager.removeTask(localAssetId);

    final uploadItem = state.uploadItems[localAssetId];
    if (uploadItem?.compressionExpected != true || _isCompressionFinished(uploadItem!.compressionState)) {
      _scheduleUploadItemRemoval(localAssetId);
    } else {
      // Do not leave a completed upload pinned forever if the app lost its
      // websocket connection while the server was encoding it.
      _scheduleUploadItemRemoval(localAssetId, delay: const Duration(minutes: 15));
    }
    if (state.errorCount == 0 && state.remainderCount <= 0) {
      _failureNotificationSent = false;
      unawaited(_clearBackupHealthNotification());
    }

    // Receipt and local registration complete the upload. Websocket events
    // only update the recent processing display; they cannot delay this
    // callback, the next transfer, or completion of a backup pass.
  }

  bool _isCompressionFinished(String compressionState) =>
      compressionState == 'completed' || compressionState == 'skipped' || compressionState == 'failed';

  void _scheduleUploadItemRemoval(String localAssetId, {Duration delay = const Duration(milliseconds: 1200)}) {
    _uploadItemRemovalTimers.remove(localAssetId)?.cancel();
    _uploadItemRemovalTimers[localAssetId] = Timer(delay, () => _removeUploadItem(localAssetId));
  }

  void _clearUploadItemRemovalTimers() {
    for (final timer in _uploadItemRemovalTimers.values) {
      timer.cancel();
    }
    _uploadItemRemovalTimers.clear();
  }

  void _handleServerCompressionProgress(ServerCompressionProgressEvent event) {
    final localAssetId = _remoteToLocalAssetIds[event.assetId];
    if (localAssetId == null) {
      // The queued/first encode event can beat the HTTP upload response. Keep
      // only the newest event for that asset until its remote ID is known.
      if (_pendingCompressionEvents.length >= 128 && !_pendingCompressionEvents.containsKey(event.assetId)) {
        _pendingCompressionEvents.remove(_pendingCompressionEvents.keys.first);
      }
      _pendingCompressionEvents[event.assetId] = event;
      return;
    }

    final finished = event.isFinished;

    _flushPendingProgress();
    final currentItem = state.uploadItems[localAssetId];
    if (currentItem == null) {
      return;
    }

    state = state.copyWith(
      uploadItems: {
        ...state.uploadItems,
        localAssetId: currentItem.copyWith(
          preparationProgress: event.progress,
          originalFileSize: event.originalBytes,
          fileSize: event.outputBytes,
          compressionExpected: true,
          compressionState: event.state,
        ),
      },
    );

    if (finished) {
      final originalBytes = event.originalBytes;
      final outputBytes = event.outputBytes;
      if (originalBytes != null && outputBytes != null && originalBytes > 0 && outputBytes > 0) {
        unawaited(_recordStorageResult(originalBytes, outputBytes));
      }
      _remoteToLocalAssetIds.remove(event.assetId);
      _pendingCompressionEvents.remove(event.assetId);
      _scheduleUploadItemRemoval(localAssetId);
    }
  }

  void _handleForegroundBackupError(String localAssetId, String errorMessage) {
    _logger.severe("Upload failed for $localAssetId: $errorMessage");

    _flushPendingProgress();
    final currentItem = state.uploadItems[localAssetId];
    if (currentItem != null) {
      state = state.copyWith(
        uploadItems: {
          ...state.uploadItems,
          localAssetId: currentItem.copyWith(isFailed: true, error: errorMessage),
        },
      );
    } else {
      state = state.copyWith(
        uploadItems: {
          ...state.uploadItems,
          localAssetId: UploadStatus(
            taskId: localAssetId,
            filename: 'Unknown',
            preparationProgress: 0,
            progress: 0,
            originalFileSize: 0,
            fileSize: 0,
            networkSpeedAsString: '',
            isFailed: true,
            error: errorMessage,
          ),
        },
      );
    }

    _uploadSpeedManager.removeTask(localAssetId);
    unawaited(_showBackupHealthNotification());
  }

  Future<void> _recordStorageResult(int originalBytes, int storedBytes) {
    _storageStatsWrite = _storageStatsWrite.then((_) async {
      final backup = _settingsRepository.appConfig.backup;
      await _settingsRepository.write(
        SettingsKey.backupUploadedOriginalBytes,
        backup.uploadedOriginalBytes + originalBytes,
      );
      await _settingsRepository.write(SettingsKey.backupStoredBytes, backup.storedBytes + storedBytes);
    });
    return _storageStatsWrite;
  }

  // The system may deny or disable notifications. Neither an upload receipt
  // nor a retry depends on being allowed to post or dismiss an alert.
  Future<void> _clearBackupHealthNotification() async {
    try {
      await FlutterLocalNotificationsPlugin().cancel(_backupHealthNotificationId);
    } catch (error, stack) {
      _logger.fine('Unable to dismiss the backup notice', error, stack);
    }
  }

  Future<void> _showBackupHealthNotification() async {
    if (_failureNotificationSent || !mounted) {
      return;
    }
    _failureNotificationSent = true;
    try {
      await FlutterLocalNotificationsPlugin().show(
        _backupHealthNotificationId,
        'backup_hero_sync_failed'.t(),
        'inhouse_backup_retry_notice'.t(),
        NotificationDetails(
          android: AndroidNotificationDetails(
            'inhouse_backup_health',
            'backup'.t(),
            importance: Importance.high,
            priority: Priority.high,
            icon: '@drawable/notification_icon',
          ),
          iOS: const DarwinNotificationDetails(presentAlert: true, presentBadge: true, presentSound: true),
        ),
      );
    } catch (error, stack) {
      _logger.fine('Unable to display the backup notice', error, stack);
    }
  }

  Future<void> startBackupWithURLSession(String userId, Future<bool> remoteSync) async {
    if (!mounted) {
      _logger.warning("Skip handleBackupResume (pre-call): notifier disposed");
      return;
    }
    _logger.info("Start background backup sequence");
    state = state.copyWith(error: BackupError.none);
    final tasks = await _backgroundUploadService.getActiveTasks(kBackupGroup);
    if (!mounted) {
      _logger.warning("Skip handleBackupResume (post-call): notifier disposed");
      return;
    }
    _logger.info("Found ${tasks.length} pending tasks");

    if (tasks.isEmpty) {
      if (!await remoteSync) {
        _logger.warning("Remote sync did not complete successfully, skipping new upload");
        return;
      }
      _logger.info("No pending tasks, starting new upload");
      return _backgroundUploadService.uploadBackupCandidates(userId);
    }

    _logger.info("Resuming upload ${tasks.length} assets");
    return _backgroundUploadService.resume();
  }
}

const _backupHealthNotificationId = 91041;

final backupCandidateProvider = FutureProvider.autoDispose<List<LocalAsset>>((ref) {
  final user = ref.watch(currentUserProvider);
  if (user == null) {
    return [];
  }

  return ref.read(foregroundUploadServiceProvider).getBackupCandidates(user.id, onlyHashed: false);
});

final candidateBackupAlbumInfoProvider = FutureProvider.autoDispose.family<List<LocalAlbum>, String>((ref, assetId) {
  return ref.read(localAssetRepository).getSourceAlbums(assetId, backupSelection: BackupSelection.selected);
});
