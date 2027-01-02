import 'dart:async';
import 'dart:math' as math;

import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/models/config/app_config.dart';
import 'package:immich_mobile/domain/models/config/timeline_config.dart';
import 'package:immich_mobile/domain/models/timeline.model.dart';
import 'package:immich_mobile/domain/services/asset.service.dart';
import 'package:immich_mobile/domain/services/timeline.service.dart';
import 'package:immich_mobile/platform/local_image_api.g.dart';
import 'package:immich_mobile/presentation/widgets/asset_viewer/viewer_asset_slot.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline.widget.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline_layout_transition.dart';
import 'package:immich_mobile/providers/asset_viewer/asset_viewer.provider.dart';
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

enum _Tap { firstPaint, buffered, duringLoad, retargeted, scrolled, dismissed, obstructed }

void main() {
  for (final tap in _Tap.values) {
    testWidgets('a 48-column tap respects the selected photo during ${tap.name}', (tester) async {
      tester.view.devicePixelRatio = 3;
      tester.view.physicalSize = const Size(1080, 2400);
      addTearDown(tester.view.reset);

      final waiting = <int, Completer<Object?>>{};
      final requested = <String>[];
      if (tap == _Tap.obstructed) {
        final messenger = tester.binding.defaultBinaryMessenger;
        BasicMessageChannel<Object?> channel(String method) => BasicMessageChannel<Object?>(
          'dev.flutter.pigeon.immich_mobile.LocalImageApi.$method',
          LocalImageApi.pigeonChannelCodec,
        );
        messenger.setMockDecodedMessageHandler(channel('requestImage'), (message) {
          final values = message! as List;
          requested.add(values.first as String);
          return (waiting[values[1] as int] = Completer<Object?>()).future;
        });
        messenger.setMockDecodedMessageHandler(channel('cancelRequest'), (message) async {
          final id = (message! as List).first as int;
          waiting.remove(id)?.complete([null]);
          return [null];
        });
      }
      final photos = List<BaseAsset>.generate(12000, (i) => LocalAssetStub.image1.copyWith(id: 'photo-$i'));
      var reads = 0;
      final delayed = switch (tap) {
        _Tap.firstPaint || _Tap.buffered || _Tap.obstructed => null,
        _ => Completer<void>(),
      };
      final service = TimelineService((
        assetSource: (i, n) async {
          reads++;
          // The first paint uses 128 photos. Hold the larger sheet read so the
          // tapped cell in the fourth row has no cached record available.
          if (delayed != null && n > 128) {
            await delayed.future;
          }
          return photos.sublist(i, math.min(i + n, photos.length));
        },
        bucketSource: () => Stream.value([TimeBucket(date: DateTime(2025), assetCount: photos.length)]),
        assetSourceAfter: null,
        origin: TimelineOrigin.main,
      ));
      addTearDown(service.dispose);
      final slot = ViewerAssetSlot(service, () => fail('the asset was already under the finger'));
      addTearDown(slot.dispose);
      int? openedIndex;
      final router = RootStackRouter.build(
        routes: [
          AutoRoute(
            initial: true,
            page: PageInfo(
              'Timeline',
              builder: (_) => const Timeline(
                withScrubber: false,
                readOnly: true,
                groupBy: GroupAssetsBy.none,
                bottomSheet: null,
                appBar: SliverToBoxAdapter(child: SizedBox.shrink()),
              ),
            ),
          ),
          AutoRoute(
            page: PageInfo(
              AssetViewerRoute.name,
              builder: (data) {
                final args = data.argsAs<AssetViewerRouteArgs>();
                return Consumer(
                  builder: (context, ref, _) {
                    openedIndex = args.initialIndex;
                    slot.select(args.initialIndex, tapped: ref.read(assetViewerProvider).currentAsset);
                    return const SizedBox();
                  },
                );
              },
            ),
          ),
        ],
      );
      addTearDown(router.dispose);

      await tester.pumpConsumerWidget(
        MaterialApp.router(routerConfig: router.config()),
        overrides: [
          emptyDownloads(),
          timelineServiceProvider.overrideWithValue(service),
          assetServiceProvider.overrideWithValue(_Assets()),
          appConfigProvider.overrideWithValue(const AppConfig(timeline: TimelineConfig(tilesPerRow: 48))),
        ],
        settle: false,
      );
      for (var frame = 0; frame < 6; frame++) {
        await tester.pump(const Duration(milliseconds: 16));
        if (tap != _Tap.buffered && find.byType(TimelineDenseAssetLayoutMarker).evaluate().isNotEmpty) {
          break;
        }
      }
      if (tap == _Tap.obstructed) {
        for (var i = 0; i < 50 && waiting.isEmpty; i++) {
          if (i % 5 == 4) {
            await tester.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 10)));
          }
          await tester.pump(const Duration(milliseconds: 16));
        }
        expect(waiting, isNotEmpty);
      }
      final panel = find.byType(TimelineDenseAssetLayoutMarker).first;
      final row = tester.widget<TimelineDenseAssetLayoutMarker>(panel);
      expect(row.columnCount, 48);
      final origin = tester.getTopLeft(panel);
      final rowNumber = delayed == null ? 1 : 3;
      final hit = origin + Offset(39.5 * row.tileExtent, (rowNumber + 0.5) * row.tileExtent);
      var index = 48 * rowNumber + 39;
      expect(row.assetKeys[index], timelineAssetLayoutKey(index));
      if (delayed == null) {
        // The visible sheet remains valid when the database buffer moves on.
        await service.loadAssets(11000, 1);
      }
      expect(service.getAssetSafe(index), isNull);
      final beforeTap = reads;
      final blocked = requested.toSet();
      await tester.tapAt(hit);
      if (delayed != null) {
        await tester.pump();
        expect(openedIndex, isNull);
        if (tap == _Tap.scrolled) {
          Scrollable.of(tester.element(panel)).position.jumpTo(120);
          await tester.pump();
          delayed.complete();
          await tester.pump(const Duration(milliseconds: 250));
          await tester.pump();
          expect(openedIndex, isNull);
          expect(tester.takeException(), isNull);
          await tester.pumpWidget(const SizedBox.shrink());
          return;
        }
        if (tap == _Tap.dismissed) {
          await tester.pumpWidget(const SizedBox.shrink());
          delayed.complete();
          await tester.pump();
          expect(openedIndex, isNull);
          expect(tester.takeException(), isNull);
          return;
        }
        if (tap == _Tap.retargeted) {
          index -= 12;
          await tester.tapAt(hit - Offset(12 * row.tileExtent, 0));
        }
        delayed.complete();
        await tester.pump();
      }
      await tester.pump();
      await tester.pump(const Duration(milliseconds: 16));
      expect(openedIndex, index);
      expect(slot.asset, same(photos[index]));
      if (delayed == null) {
        expect(reads, beforeTap);
      }
      if (tap == _Tap.obstructed) {
        // The viewer is still on top. Neither a lost reply nor an upgrade
        // retry may keep the underlying sheet using the phone's connections.
        expect(waiting, isEmpty);
        final before = requested.length;
        await tester.pump(const Duration(seconds: 3));
        expect(requested, hasLength(before));
        expect(await router.maybePop(), isTrue);
        await tester.pump();
        await tester.pump(const Duration(milliseconds: 350));
        for (var i = 0; i < 50 && waiting.isEmpty; i++) {
          if (i % 5 == 4) {
            await tester.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 10)));
          }
          await tester.pump(const Duration(milliseconds: 16));
        }
        expect(waiting, isNotEmpty);
        expect(requested.skip(before).toSet().intersection(blocked), isNotEmpty);
      }
      expect(tester.takeException(), isNull);
      await tester.pumpWidget(const SizedBox.shrink());
      expect(tester.binding.transientCallbackCount, 0);
      expect(waiting, isEmpty);
    });
  }
}
