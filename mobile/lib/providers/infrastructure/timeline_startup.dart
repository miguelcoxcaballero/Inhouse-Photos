import 'package:immich_mobile/launch_probe.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/providers/infrastructure/store.provider.dart';
import 'package:immich_mobile/providers/infrastructure/timeline.provider.dart';
import 'package:logging/logging.dart';

/// Start the normal local timeline query while Material loads translations
/// and routes. The guarded page is still the first place that draws photos
/// or requests an image. No extra copies of the user's photos are kept.
Future<void> warmStoredTimeline(WidgetRef ref) async {
  final context = ref.context;
  final store = ref.read(storeServiceProvider);
  final user = store.tryGet(StoreKey.currentUser)?.id;
  final server = store.tryGet(StoreKey.serverUrl);
  final endpoint = store.tryGet(StoreKey.serverEndpoint);
  final session = store.tryGet(StoreKey.accessToken);
  if (user == null ||
      user.isEmpty ||
      server == null ||
      server.isEmpty ||
      endpoint == null ||
      endpoint.isEmpty ||
      session == null ||
      session.isEmpty) {
    return;
  }

  try {
    // Wait for the partner list instead of starting one query with an
    // empty owner list and throwing it away when the real owners arrive.
    startupEvent('prepare');
    final owners = await ref.read(timelineUsersProvider.future);
    if (!context.mounted ||
        store.tryGet(StoreKey.currentUser)?.id != user ||
        store.tryGet(StoreKey.serverUrl) != server ||
        store.tryGet(StoreKey.serverEndpoint) != endpoint ||
        store.tryGet(StoreKey.accessToken) != session ||
        !owners.contains(user) ||
        ref.read(timelineUsersProvider).asData?.value.contains(user) != true) {
      return;
    }
    startupEvent('warm');
    ref.read(timelineServiceProvider);
  } catch (error, stack) {
    // The main route owns error reporting and can retry the regular read.
    Logger('Timeline').fine('Could not prepare the local timeline', error, stack);
  }
}
