import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/services/timeline.service.dart';
import 'package:immich_mobile/presentation/widgets/timeline/fixed/segment.model.dart';
import 'package:mocktail/mocktail.dart';

import '../../../fixtures/asset.stub.dart';

class _Timeline extends Mock implements TimelineService {}

void main() {
  late DenseAssetChunkStore store;
  late _Timeline service;
  late int revision;
  void zoom(int columns) => store.configure(columnCount: columns, viewportHeight: 800, tileExtent: 360 / columns);
  List<BaseAsset> assets(int count, BaseAsset value) => List<BaseAsset>.filled(count, value);

  setUp(() {
    store = DenseAssetChunkStore();
    service = _Timeline();
    revision = 1;
    when(() => service.cacheRevision).thenAnswer((_) => revision);
    when(() => service.totalAssets).thenReturn(9000);
    when(() => service.hasRange(any(), any())).thenReturn(false);
    zoom(12);
  });

  test('rebuilds reuse the exact same row until a backup changes its revision', () {
    when(() => service.hasRange(96, 48)).thenReturn(true);
    when(
      () => service.getAssets(96, 48),
    ).thenAnswer((_) => assets(48, revision == 1 ? LocalAssetStub.image1 : LocalAssetStub.image2));
    final first = store.getRow(service, index: 96, count: 48)!;
    for (var i = 0; i < 30; i++) {
      expect(store.getRow(service, index: 96, count: 48), same(first));
    }
    expect(first.first, same(LocalAssetStub.image1));
    revision++;
    expect(store.getRow(service, index: 96, count: 48)!.first, same(LocalAssetStub.image2));
    verify(() => service.getAssets(96, 48)).called(2);
  });

  for (final failing in [false, true]) {
    test('a late ${failing ? "error" : "result"} at 12 columns cannot evict the new 48-column panel', () async {
      final oldRead = Completer<List<BaseAsset>>();
      when(() => service.loadAssets(0, 1024)).thenAnswer((_) => oldRead.future);
      when(() => service.loadAssets(0, 2048)).thenAnswer((_) async => assets(2048, LocalAssetStub.image2));
      final oldPanel = store.loadRow(service, index: 15, count: 12);
      zoom(48);
      final selected = await store.loadRow(service, index: 1350, count: 192);
      expect(selected, hasLength(192));
      if (failing) {
        final expectation = expectLater(oldPanel, throwsArgumentError);
        oldRead.completeError(ArgumentError('old panel'));
        await expectation;
      } else {
        oldRead.complete(assets(1024, LocalAssetStub.image1));
        expect((await oldPanel).first, same(LocalAssetStub.image2));
      }
      final row = store.getRow(service, index: 1200, count: 48);
      expect(row, hasLength(48));
      expect(row!.last, same(LocalAssetStub.image2));
      verify(() => service.loadAssets(0, 2048)).called(1);
    });
  }

  test('a revision arriving in the middle of a read cannot mix old and new photos', () async {
    final read = Completer<List<BaseAsset>>();
    when(
      () => service.loadAssets(0, 1024),
    ).thenAnswer((_) async => revision == 1 ? read.future : assets(1024, LocalAssetStub.image2));
    when(() => service.loadAssets(1024, 1024)).thenAnswer((_) async => assets(1024, LocalAssetStub.image2));
    final pending = store.loadRow(service, index: 1020, count: 12);
    revision++;
    read.complete(assets(1024, LocalAssetStub.image1));
    final row = await pending;
    expect(row, hasLength(12));
    expect(row, everyElement(same(LocalAssetStub.image2)));
  });
}
