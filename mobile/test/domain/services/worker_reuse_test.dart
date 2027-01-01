import 'package:drift/drift.dart' as drift;
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/setting.model.dart';
import 'package:immich_mobile/domain/models/settings_key.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/domain/services/setting.service.dart';
import 'package:immich_mobile/domain/services/store.service.dart';
import 'package:immich_mobile/entities/store.entity.dart';
import 'package:immich_mobile/infrastructure/repositories/db.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/store.repository.dart';

void main() {
  test('a reused isolate reads only its current library and settings', () async {
    for (final generation in [1, 2]) {
      final db = Drift(drift.DatabaseConnection(NativeDatabase.memory(), closeStreamsSynchronously: true));
      final settings = await SettingsRepository.ensureInitialized(db);
      final active = await StoreService.init(storeRepository: DriftStoreRepository(db), listenUpdates: false);
      try {
        expect(Store, same(active));
        expect(Store.tryGet(StoreKey.deviceId), isNull);
        expect(settings.appConfig.backup.enabled, isFalse);
        expect(await SettingsRepository.ensureInitialized(db), same(settings));
        await active.put(StoreKey.deviceId, 'device-$generation');
        await settings.write(SettingsKey.backupEnabled, true);
        expect(Store.tryGet(StoreKey.deviceId), 'device-$generation');
        expect(SettingsRepository.instance.appConfig.backup.enabled, isTrue);
        expect(AppSetting.get(Setting.advancedTroubleshooting), isFalse);
        await AppSetting.set(Setting.advancedTroubleshooting, true);
        expect(active.tryGet(StoreKey.advancedTroubleshooting), isTrue);
      } finally {
        await active.dispose();
        await db.close();
      }
    }
  });
}
