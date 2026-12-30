import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/models/timeline.model.dart';
import 'package:immich_mobile/domain/services/timeline.service.dart';
import 'package:immich_mobile/presentation/widgets/asset_viewer/viewer_asset_slot.dart';

import '../../../fixtures/asset.stub.dart';

void main() {
  late TimelineService timeline;
  late ViewerAssetSlot slot;
  late Completer<List<BaseAsset>> read;
  late int settled;
  setUp(() {
    settled = 0;
    read = Completer();
    timeline = TimelineService((
      assetSource: (index, count) async => index == 0 ? [LocalAssetStub.image1] : read.future,
      bucketSource: () => Stream.value(const [Bucket(assetCount: 5000)]),
      assetSourceAfter: null,
      origin: TimelineOrigin.main,
    ));
    slot = ViewerAssetSlot(timeline, () => settled++);
  });
  tearDown(() async {
    slot.dispose();
    if (!read.isCompleted) {
      read.complete([]);
    }
    await timeline.dispose();
  });

  test('an atlas tap outside the current buffer opens the actual asset synchronously', () async {
    await timeline.watchBuckets().first;
    expect(timeline.getAssetSafe(3000), isNull);
    slot.select(3000, tapped: LocalAssetStub.image2);
    expect(slot.asset, same(LocalAssetStub.image2));
    expect(slot.failed, isFalse);
    expect(settled, 0);
  });

  test('missing adjacent page loads on demand', () async {
    await timeline.watchBuckets().first;
    slot.select(3000);
    read.complete(List.filled(1024, LocalAssetStub.image2));
    await Future<void>.delayed(Duration.zero);
    expect(slot.asset, same(LocalAssetStub.image2));
    expect(settled, 1);
  });

  test('a late page cannot replace a newer selection', () async {
    await timeline.watchBuckets().first;
    slot.select(3000);
    slot.select(0);
    read.complete(List.filled(1024, LocalAssetStub.image2));
    await Future<void>.delayed(Duration.zero);
    expect(slot.asset, same(LocalAssetStub.image1));
    expect(settled, 0);
  });

  test('missing assets leave the spinner and retries can recover', () async {
    await timeline.watchBuckets().first;
    slot.select(9000);
    await Future<void>.delayed(Duration.zero);
    expect(slot.failed, isTrue);
    slot.select(0);
    expect(slot.failed, isFalse);
    expect(slot.asset, same(LocalAssetStub.image1));
  });

  test('disposed page ignores its outstanding read', () async {
    await timeline.watchBuckets().first;
    slot.select(3000);
    slot.dispose();
    read.complete([]);
    await Future<void>.delayed(Duration.zero);
    expect(settled, 0);
  });
}
