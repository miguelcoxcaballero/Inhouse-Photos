import 'dart:convert';
import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/models/config/app_config.dart';
import 'package:immich_mobile/domain/models/config/timeline_config.dart';
import 'package:immich_mobile/domain/models/timeline.model.dart';
import 'package:immich_mobile/domain/services/timeline.service.dart';
import 'package:immich_mobile/presentation/widgets/images/sharp_preview_cache.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline.widget.dart';
import 'package:immich_mobile/providers/infrastructure/settings.provider.dart';
import 'package:immich_mobile/providers/infrastructure/timeline.provider.dart';
import 'package:thumbhash/thumbhash.dart' as thumbhash;

import '../../../test_utils/gallery_downloads.dart';
import '../../../widget_tester_extensions.dart';

String _testThumbHash() {
  final rgba = Uint8List.fromList([
    for (var index = 0; index < 16; index++) ...[220, 70 + index, 35, 255],
  ]);
  return base64Encode(thumbhash.rgbaToThumbHash(4, 4, rgba));
}

TimelineService _denseService(int assetCount, {int assetsPerBucket = 1, ui.Image? firstPreview}) {
  final hash = _testThumbHash();
  final now = DateTime(2026, 8, 25);
  final assets = List<BaseAsset>.generate(
    assetCount,
    (index) => RemoteAsset(
      id: 'remote-$index',
      name: 'photo-$index.jpg',
      ownerId: 'owner',
      checksum: 'checksum-$index',
      type: AssetType.image,
      createdAt: now.subtract(Duration(days: index)),
      updatedAt: now,
      width: 4032,
      height: 3024,
      thumbHash: hash,
      isEdited: false,
    ),
    growable: false,
  );
  if (firstPreview != null) {
    sharpPreviewCache.put(firstPreview, {sharpPreviewKey(assets.first): const Rect.fromLTWH(0, 0, 32, 32)});
  }
  final bucketCount = (assetCount / assetsPerBucket).ceil();
  final buckets = List<Bucket>.generate(
    bucketCount,
    (index) => TimeBucket(
      date: now.subtract(Duration(days: index)),
      assetCount: math.min(assetsPerBucket, assetCount - (index * assetsPerBucket)),
    ),
    growable: false,
  );
  return TimelineService((
    assetSource: (offset, count) async => assets.skip(offset).take(count).toList(growable: false),
    bucketSource: () => Stream.value(buckets),
    assetSourceAfter: null,
    origin: TimelineOrigin.main,
  ));
}

void main() {
  testWidgets('a partial preview cannot erase offline cells during a pinch', (tester) async {
    tester.view.devicePixelRatio = 3;
    tester.view.physicalSize = const Size(1080, 2280);
    addTearDown(tester.view.reset);
    addTearDown(sharpPreviewCache.clear);
    await tester.runAsync(() async {
      final recording = ui.PictureRecorder();
      Canvas(recording).drawColor(const Color(0xff1954f4), BlendMode.src);
      final picture = recording.endRecording();
      final first = await picture.toImage(32, 32);
      picture.dispose();
      const count = 4 * 48;
      final service = _denseService(count, assetsPerBucket: count, firstPreview: first);
      first.dispose();
      addTearDown(service.dispose);
      await tester.pumpConsumerWidget(
        const Timeline(
          withScrubber: false,
          readOnly: true,
          appBar: SliverToBoxAdapter(child: SizedBox.shrink()),
          bottomSheet: null,
        ),
        overrides: [
          emptyDownloads(),
          timelineServiceProvider.overrideWithValue(service),
          appConfigProvider.overrideWithValue(const AppConfig(timeline: TimelineConfig(tilesPerRow: 48))),
        ],
        settle: false,
      );
      await _settle(tester, const Duration(milliseconds: 1250));
      final dynamic panel = tester
          .widgetList<CustomPaint>(find.byType(CustomPaint))
          .map((paint) => paint.painter)
          .firstWhere((painter) => painter.runtimeType.toString() == '_DenseAssetRowPainter');
      expect(panel.itemCount, count);
      final image = panel.atlas as ui.Image;
      final pixels = (await image.toByteData())!;
      final cell = image.width ~/ 48;
      int centre(int i) => ((i ~/ 48 * cell + cell ~/ 2) * image.width + (i % 48 * cell + cell ~/ 2)) * 4;
      expect(pixels.getUint8(centre(0) + 2), greaterThan(200), reason: 'cached blue preview');
      for (var i = 1; i < count; i++) {
        expect(pixels.getUint8(centre(i)), greaterThan(170), reason: 'red ThumbHash at index $i');
      }
    });
    await tester.pumpWidget(const SizedBox.shrink());
    expect(tester.takeException(), isNull);
  });

  testWidgets('48-column gallery produces visible atlases instead of a grey viewport', (tester) async {
    tester.view.devicePixelRatio = 3;
    tester.view.physicalSize = const Size(1206, 2619);
    addTearDown(tester.view.reset);

    final service = _denseService(160);
    addTearDown(service.dispose);
    await tester.runAsync(() async {
      await tester.pumpConsumerWidget(
        const Timeline(
          withScrubber: false,
          readOnly: true,
          appBar: SliverToBoxAdapter(child: SizedBox.shrink()),
          bottomSheet: null,
        ),
        overrides: [
          emptyDownloads(),
          timelineServiceProvider.overrideWithValue(service),
          appConfigProvider.overrideWithValue(const AppConfig(timeline: TimelineConfig(tilesPerRow: 48))),
        ],
      );
      await tester.pump();
      await Future<void>.delayed(const Duration(seconds: 3));
    });
    await tester.pump();

    final densePainters = tester
        .widgetList<CustomPaint>(find.byType(CustomPaint))
        .map((paint) => paint.painter)
        .where((painter) => painter.runtimeType.toString() == '_DenseAssetRowPainter')
        .toList(growable: false);
    expect(densePainters, isNotEmpty);
    expect(densePainters.where((painter) => (painter as dynamic).atlas != null), hasLength(densePainters.length));
    expect(tester.takeException(), isNull);
  });

  for (final columnCount in [24, 48]) {
    testWidgets('scrolling past the resident asset window leaves no blank panels at $columnCount columns', (
      tester,
    ) async {
      tester.view.devicePixelRatio = 3;
      tester.view.physicalSize = const Size(1206, 2619);
      addTearDown(tester.view.reset);

      // Well past `kTimelineAssetLoadBatchSize`, so the panels below the fold
      // are built before their rows are resident and have to fall back to the
      // cached atlas instead of to a separate placeholder widget. 48 columns is
      // the level the blurry/grey/flicker reports came from.
      final service = _denseService(3600, assetsPerBucket: 400);
      addTearDown(service.dispose);

      await tester.runAsync(() async {
        await tester.pumpConsumerWidget(
          const Timeline(
            withScrubber: false,
            readOnly: true,
            appBar: SliverToBoxAdapter(child: SizedBox.shrink()),
            bottomSheet: null,
          ),
          overrides: [
            emptyDownloads(),
            timelineServiceProvider.overrideWithValue(service),
            appConfigProvider.overrideWithValue(AppConfig(timeline: TimelineConfig(tilesPerRow: columnCount))),
          ],
        );
        await Future<void>.delayed(const Duration(seconds: 1));
        await tester.pump();

        await tester.drag(find.byType(Timeline), const Offset(0, -1800));
        await _settle(tester, const Duration(seconds: 2));
        await tester.drag(find.byType(Timeline), const Offset(0, 900));
        await _settle(tester, const Duration(seconds: 2));
      });
      await tester.pump();

      final densePainters = tester
          .widgetList<CustomPaint>(find.byType(CustomPaint))
          .map((paint) => paint.painter)
          .where((painter) => painter.runtimeType.toString() == '_DenseAssetRowPainter')
          .toList(growable: false);
      expect(densePainters, isNotEmpty);
      expect(
        densePainters.where((painter) => (painter as dynamic).atlas != null),
        hasLength(densePainters.length),
        reason: 'every panel that survived the scroll must still have something to paint',
      );
      expect(tester.takeException(), isNull);
    });
  }
}

Future<void> _settle(WidgetTester tester, Duration total) async {
  const step = Duration(milliseconds: 50);
  for (var elapsed = Duration.zero; elapsed < total; elapsed += step) {
    await tester.pump(step);
    await Future<void>.delayed(step);
  }
  await tester.pump();
}
