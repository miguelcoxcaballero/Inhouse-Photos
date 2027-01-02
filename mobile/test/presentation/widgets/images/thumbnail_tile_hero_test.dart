import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/config/app_config.dart';
import 'package:immich_mobile/presentation/widgets/images/thumbnail_tile.widget.dart';
import 'package:immich_mobile/providers/asset_viewer/asset_viewer.provider.dart';
import 'package:immich_mobile/providers/infrastructure/settings.provider.dart';

import '../../../fixtures/asset.stub.dart';
import '../../../widget_tester_extensions.dart';

class _ViewingFavorite extends AssetViewerStateNotifier {
  @override
  AssetViewerState build() => AssetViewerState(currentAsset: _favorite);
}

final _favorite = LocalAssetStub.image1.copyWith(isFavorite: true);

void main() {
  for (final skipFrames in [false, true]) {
    testWidgets('a favorite keeps its heart after closing the viewer (skip return frames: $skipFrames)', (tester) async {
      final navigator = GlobalKey<NavigatorState>();
      final heart = find.byIcon(Icons.favorite_rounded);
      await tester.pumpConsumerWidget(
        MaterialApp(
          navigatorKey: navigator,
          home: Scaffold(body: SizedBox.square(dimension: 120, child: ThumbnailTile(_favorite))),
        ),
        overrides: [
          assetViewerProvider.overrideWith(_ViewingFavorite.new),
          appConfigProvider.overrideWithValue(const AppConfig()),
        ],
      );
      expect(heart, findsOneWidget);
      const duration = Duration(milliseconds: 300);
      final dismissed = navigator.currentState!.push<void>(
        PageRouteBuilder<void>(
          transitionDuration: duration,
          reverseTransitionDuration: duration,
          pageBuilder: (context, animation, secondaryAnimation) => Scaffold(
            body: Hero(tag: '${_favorite.heroTag}_0', child: const SizedBox.expand()),
          ),
        ),
      );
      await tester.pumpAndSettle();
      expect(heart, findsNothing);
      navigator.currentState!.pop();
      await tester.pump();
      if (skipFrames) {
        // A busy image decode can take longer than the whole reverse flight.
        await tester.pump(duration + const Duration(milliseconds: 16));
      } else {
        await tester.pump(const Duration(milliseconds: 16));
        expect(heart, findsNothing);
      }
      await tester.pumpAndSettle();
      await dismissed;
      expect(heart, findsOneWidget);
    });
  }
}
