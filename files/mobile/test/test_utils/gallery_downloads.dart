import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/repositories/download.repository.dart';
import 'package:mocktail/mocktail.dart';

import '../repository.mocks.dart';

// The timeline's download badge also starts recovery of unfinished Live
// Photos. Keep its real state and callbacks, but avoid opening the platform
// downloader and spawning a database isolate in a fake-time widget test.
Override emptyDownloads() {
  final repository = MockDownloadRepository();
  when(() => repository.usesPairedLivePhotos).thenReturn(false);
  when(repository.getLiveVideoTasks).thenAnswer((_) async => []);
  return downloadRepositoryProvider.overrideWithValue(repository);
}
