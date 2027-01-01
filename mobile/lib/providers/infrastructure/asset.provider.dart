import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/services/asset.service.dart';
import 'package:immich_mobile/domain/services/local_thumbhash.service.dart';
import 'package:immich_mobile/infrastructure/repositories/local_asset.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/local_location.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/remote_asset.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/trashed_local_asset.repository.dart';
import 'package:immich_mobile/providers/infrastructure/db.provider.dart';
import 'package:immich_mobile/providers/user.provider.dart';
import 'package:immich_mobile/repositories/asset_api.repository.dart';
import 'package:immich_mobile/repositories/asset_media.repository.dart';

final localAssetRepository = Provider<LocalAssetRepository>(
  (ref) => ref.watch(driftProvider).localAssetRepository,
);

/// Generates the blurry previews local photos need to appear instantly.
///
/// Kept alive for the session and stopped when the provider is disposed; the
/// service itself yields to the grid whenever a person is looking at
/// thumbnails, so it only ever uses capacity nothing else wants.
final localThumbHashServiceProvider = Provider<LocalThumbHashService>((ref) {
  final service = LocalThumbHashService(ref.watch(localAssetRepository));
  ref.onDispose(service.stop);
  return service;
});

final remoteAssetRepositoryProvider = Provider<RemoteAssetRepository>(
  (ref) => ref.watch(driftProvider).remoteAssetRepository,
);

final remoteExifRepositoryProvider = Provider((ref) => ref.watch(driftProvider).remoteExifRepository);

final trashedLocalAssetRepository = Provider<TrashedLocalAssetRepository>(
  (ref) => ref.watch(driftProvider).trashedLocalAssetRepository,
);

final assetServiceProvider = Provider(
  (ref) => AssetService(
    remoteRepository: ref.watch(remoteAssetRepositoryProvider),
    exifRepository: ref.watch(remoteExifRepositoryProvider),
    localRepository: ref.watch(localAssetRepository),
    apiRepository: ref.watch(assetApiRepositoryProvider),
    mediaRepository: ref.watch(assetMediaRepositoryProvider),
    trashedLocalRepository: ref.watch(trashedLocalAssetRepository),
    localLocationReader: const LocalLocationRepository().read,
  ),
);

final placesProvider = FutureProvider<List<(String, String)>>((ref) {
  final assetService = ref.watch(assetServiceProvider);
  final auth = ref.watch(currentUserProvider);

  if (auth == null) {
    return Future.value(const []);
  }

  return assetService.getPlaces(auth.id);
});
