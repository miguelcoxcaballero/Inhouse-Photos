import 'dart:async';

import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/models/config/app_config.dart';
import 'package:immich_mobile/domain/models/config/timeline_config.dart';
import 'package:immich_mobile/domain/models/timeline.model.dart';
import 'package:immich_mobile/domain/services/asset.service.dart';
import 'package:immich_mobile/domain/services/timeline.service.dart';
import 'package:immich_mobile/platform/local_image_api.g.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline.widget.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline_layout_transition.dart';
import 'package:immich_mobile/providers/infrastructure/asset.provider.dart';
import 'package:immich_mobile/providers/infrastructure/settings.provider.dart';
import 'package:immich_mobile/providers/infrastructure/timeline.provider.dart';
import 'package:immich_mobile/routing/router.dart';

import '../../../fixtures/asset.stub.dart';
import '../../../test_utils/gallery_downloads.dart';
import '../../../widget_tester_extensions.dart';

class _Assets extends Fake implements AssetService {
  @override
  Stream<BaseAsset?> watchAsset(BaseAsset asset) => const Stream.empty();
}

void main() {
  testWidgets('48 columns release pending cells for the viewer and resume after closing or remounting', (tester) async {
    tester.view.devicePixelRatio = 3;
    tester.view.physicalSize = const Size(1080, 2400);
    addTearDown(tester.view.reset);
    final messenger = tester.binding.defaultBinaryMessenger;
    BasicMessageChannel<Object?> channel(String method) => BasicMessageChannel<Object?>(
      'dev.flutter.pigeon.immich_mobile.LocalImageApi.$method',
      LocalImageApi.pigeonChannelCodec,
    );
    final seen = <String>[];
    final cancelled = <int>[];
    final replies = <int, Completer<Object?>>{};
    messenger.setMockDecodedMessageHandler(channel('requestImage'), (message) {
      final values = message! as List;
      seen.add(values.first as String);
      expect(values.sublist(2, 4), [23, 23]);
      final request = Completer<Object?>();
      replies[values[1] as int] = request;
      return request.future;
    });
    messenger.setMockDecodedMessageHandler(channel('cancelRequest'), (message) async {
      final id = (message! as List).first as int;
      cancelled.add(id);
      replies.remove(id)?.complete([null]);
      return [null];
    });
    final photos = List<BaseAsset>.generate(8, (i) => LocalAssetStub.image1.copyWith(id: 'refill-$i'));
    Future<void> waitForCells() async {
      // The first cache lookup waits for the real platform temp directory.
      // Let it finish without advancing either image timeout.
      for (var i = 0; i < 50 && replies.length < photos.length; ++i) {
        if (i % 5 == 4) {
          await tester.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 10)));
        }
        await tester.pump(const Duration(milliseconds: 16));
      }
      expect(replies, hasLength(photos.length));
    }

    Future<void> show({bool openViewer = false}) async {
      final service = TimelineService((
        assetSource: (i, n) async => photos.skip(i).take(n).toList(),
        bucketSource: () => Stream.value([TimeBucket(date: DateTime(2025), assetCount: photos.length)]),
        assetSourceAfter: null,
        origin: TimelineOrigin.main,
      ));
      addTearDown(service.dispose);
      const grid = Timeline(
        withScrubber: false,
        readOnly: true,
        groupBy: GroupAssetsBy.none,
        bottomSheet: null,
        appBar: SliverToBoxAdapter(child: SizedBox.shrink()),
      );
      int? opened;
      final router = RootStackRouter.build(
        routes: [
          AutoRoute(initial: true, page: PageInfo('Timeline', builder: (_) => grid)),
          AutoRoute(
            page: PageInfo(
              AssetViewerRoute.name,
              builder: (data) {
                opened = data.argsAs<AssetViewerRouteArgs>().initialIndex;
                return const SizedBox.shrink();
              },
            ),
          ),
        ],
      );
      addTearDown(router.dispose);
      await tester.pumpConsumerWidget(
        openViewer ? MaterialApp.router(routerConfig: router.config()) : grid,
        overrides: [
          emptyDownloads(),
          timelineServiceProvider.overrideWithValue(service),
          assetServiceProvider.overrideWithValue(_Assets()),
          appConfigProvider.overrideWithValue(const AppConfig(timeline: TimelineConfig(tilesPerRow: 48))),
        ],
        settle: false,
      );
      await waitForCells();
      if (openViewer) {
        for (final selected in [3, 5]) {
          final started = seen.length;
          final batch = seen.sublist(started - photos.length);
          final panel = find.byType(TimelineDenseAssetLayoutMarker).first;
          final row = tester.widget<TimelineDenseAssetLayoutMarker>(panel);
          await tester.tapAt(tester.getTopLeft(panel) + Offset((selected + .5) * row.tileExtent, .5 * row.tileExtent));
          await tester.pump();
          await tester.pump(const Duration(milliseconds: 350));
          expect(opened, selected);
          expect(cancelled, hasLength(started));
          expect(replies, isEmpty);
          // Wait past the usual automatic retry. Nobody needs these cells
          // until the foreground route has been dismissed.
          await tester.pump(const Duration(seconds: 3));
          expect(seen, hasLength(started));
          expect(await router.maybePop(), isTrue);
          await tester.pump();
          await tester.pump(const Duration(milliseconds: 350));
          await waitForCells();
          expect(seen.skip(started), unorderedEquals(batch));
        }
      }
      await tester.pumpWidget(const SizedBox.shrink());
      await tester.pump();
      expect(tester.takeException(), isNull);
    }

    await show();
    expect(seen, hasLength(8));
    expect(cancelled, hasLength(8));
    await show();
    expect(seen.skip(8), unorderedEquals(seen.take(8)));
    expect(cancelled, hasLength(16));
    expect(replies, isEmpty);
    await show(openViewer: true);
    expect(cancelled, hasLength(seen.length));
    expect(replies, isEmpty);
  });
}
