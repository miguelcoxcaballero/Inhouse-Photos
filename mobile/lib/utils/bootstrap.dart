import 'package:immich_mobile/launch_probe.dart';
import 'package:background_downloader/background_downloader.dart';
import 'package:immich_mobile/constants/constants.dart';
import 'package:immich_mobile/domain/services/log.service.dart';
import 'package:immich_mobile/domain/services/store.service.dart';
import 'package:immich_mobile/extensions/translate_extensions.dart';
import 'package:immich_mobile/infrastructure/repositories/db.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/log.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/logger_db.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/network.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/store.repository.dart';
import 'package:immich_mobile/utils/debug_print.dart';
import 'package:logging/logging.dart';
import 'package:photo_manager/photo_manager.dart';
import 'package:sqlite3/common.dart';

void configureFileDownloaderNotifications() {
  FileDownloader().configureNotificationForGroup(
    kDownloadGroupImage,
    running: TaskNotification('downloading_media'.t(), '${'file_name_text'.t()}: {filename}'),
    complete: TaskNotification('download_finished'.t(), '${'file_name_text'.t()}: {filename}'),
    progressBar: true,
  );

  FileDownloader().configureNotificationForGroup(
    kDownloadGroupVideo,
    running: TaskNotification('downloading_media'.t(), '${'file_name_text'.t()}: {filename}'),
    complete: TaskNotification('download_finished'.t(), '${'file_name_text'.t()}: {filename}'),
    progressBar: true,
  );

  FileDownloader().configureNotificationForGroup(
    kManualUploadGroup,
    running: TaskNotification('uploading_media'.t(), 'backup_background_service_in_progress_notification'.t()),
    complete: TaskNotification('upload_finished'.t(), 'backup_background_service_complete_notification'.t()),
    groupNotificationId: kManualUploadGroup,
  );

  FileDownloader().configureNotificationForGroup(
    kBackupGroup,
    running: TaskNotification('uploading_media'.t(), 'backup_background_service_in_progress_notification'.t()),
    complete: TaskNotification('upload_finished'.t(), 'backup_background_service_complete_notification'.t()),
    groupNotificationId: kBackupGroup,
  );
}

abstract final class Bootstrap {
  static Future<(Drift, DriftLogger)> initDomain({bool listenStoreUpdates = true, bool shouldBufferLogs = true}) async {
    // Neither platform channel reads the database. Start them immediately.
    // Wait for all three before callers can begin migrations or schedule work.
    final databases = _openDatabases(listenStoreUpdates, shouldBufferLogs);
    await Future.wait<Object?>([
      databases,
      NetworkRepository.init(),
      // Remove once all asset operations are migrated to Native APIs.
      PhotoManager.setIgnorePermissionCheck(true),
    ]);
    return databases;
  }

  static Future<(Drift, DriftLogger)> _openDatabases(bool listenStoreUpdates, bool shouldBufferLogs) async {
    await configureSqliteCache();
    startupEvent('sqlite');
    final (db, updatePool) = await openSqliteConnectionWithUpdatePool(name: 'immich');
    startupEvent('opened');
    final drift = Drift.sqlite(db, updatePool);
    final store = StoreService.init(storeRepository: DriftStoreRepository(drift), listenUpdates: listenStoreUpdates);
    final logDb = SettingsRepository.ensureInitialized(
      drift,
    ).then((settings) => _initLogger(settingsRepository: settings, shouldBufferLogs: shouldBufferLogs));
    startupEvent('settings');
    await Future.wait<Object?>([store, logDb]);
    startupEvent('store');
    return (drift, await logDb);
  }
}

Future<DriftLogger> _initLogger({required SettingsRepository settingsRepository, bool shouldBufferLogs = true}) async {
  Future<DriftLogger> open() async => DriftLogger.sqlite(await openSqliteConnection(name: 'immich_logs'));

  startupEvent('log');
    DriftLogger logDb = await open();
    startupEvent('logdb');
  bool wasCorrupt = false;
  try {
    await logDb.customSelect('SELECT COUNT(*) FROM logger_messages').get();
  } on SqliteException catch (error) {
    if (error.resultCode != SqlError.SQLITE_CORRUPT && error.resultCode != SqlError.SQLITE_NOTADB) {
      await logDb.close();
      rethrow;
    }
    dPrint(() => 'Logs database is corrupt, recreating it');
    await logDb.close();
    await deleteSqliteDatabase(name: 'immich_logs');
    logDb = await open();
    wasCorrupt = true;
  }

  startupEvent('logger');
    await LogService.init(
    logRepository: LogRepository(logDb),
    settingsRepository: settingsRepository,
    shouldBuffer: shouldBufferLogs,
  );
  if (wasCorrupt) {
    Logger('bootstrap:initLogger').warning('Logs database was corrupt and has been recreated');
  }
  return logDb;
}
