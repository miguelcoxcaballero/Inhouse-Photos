import 'package:background_downloader/background_downloader.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/repositories/file_media.repository.dart';
import 'package:immich_mobile/services/download.service.dart';
import 'package:mocktail/mocktail.dart';

import '../repository.mocks.dart';

void main() {
  test('single-file downloads deliver progress without scanning all records at gallery startup', () async {
    final repository = MockDownloadRepository();
    when(() => repository.usesPairedLivePhotos).thenReturn(false);
    when(repository.getLiveVideoTasks).thenAnswer((_) async => []);
    final service = DownloadService(const FileMediaRepository(), repository);
    double? progress;
    service.onTaskProgress = (update) => progress = update.progress;
    final send =
        verify(() => repository.onTaskProgress = captureAny()).captured.last as void Function(TaskProgressUpdate);
    send(TaskProgressUpdate(DownloadTask(url: 'https://example.invalid/photo.jpg'), 0.6));
    expect(progress, 0.6);
    await Future<void>.delayed(Duration.zero);
    verifyNever(repository.getLiveVideoTasks);
  });

  test('paired downloads still check for interrupted Live Photos', () async {
    final repository = MockDownloadRepository();
    when(() => repository.usesPairedLivePhotos).thenReturn(true);
    when(repository.getLiveVideoTasks).thenAnswer((_) async => []);
    DownloadService(const FileMediaRepository(), repository);
    await Future<void>.delayed(Duration.zero);
    verify(repository.getLiveVideoTasks).called(1);
  });

  test('offline history does not prevent the gallery from subscribing to progress', () async {
    final repository = MockDownloadRepository();
    when(() => repository.usesPairedLivePhotos).thenReturn(true);
    when(repository.getLiveVideoTasks).thenAnswer((_) async => throw StateError('offline'));
    DownloadService(const FileMediaRepository(), repository);
    await Future<void>.delayed(Duration.zero);
    verify(() => repository.onTaskProgress = any()).called(1);
  });
}
