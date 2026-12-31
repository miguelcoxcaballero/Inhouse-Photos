import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/presentation/widgets/asset_viewer/viewer_opening.dart';
import 'package:immich_mobile/presentation/widgets/images/sharp_preview_cache.dart';
import 'package:immich_mobile/widgets/common/immich_loading_indicator.dart';
import 'package:immich_mobile/widgets/photo_view/photo_view.dart';

import '../../../fixtures/asset.stub.dart';
import '../../../widget_tester_extensions.dart';

ui.Image _sheet() {
  final recorder = ui.PictureRecorder();
  final canvas = Canvas(recorder);
  canvas.drawColor(Colors.blue, BlendMode.src);
  canvas.drawRect(const Rect.fromLTWH(12, 0, 12, 12), Paint()..color = Colors.orange);
  final picture = recorder.endRecording();
  try {
    return picture.toImageSync(24, 12);
  } finally {
    picture.dispose();
  }
}

class _Stream extends ImageStreamCompleter {
  late ImageStreamListener latest;

  @override
  void addListener(ImageStreamListener listener) {
    latest = listener;
    super.addListener(listener);
  }

  void deliver(ui.Image image) => setImage(ImageInfo(image: image.clone()));
}

class _Photo extends ImageProvider<_Photo> {
  final stream = _Stream();
  int starts = 0;

  @override
  Future<_Photo> obtainKey(ImageConfiguration configuration) => SynchronousFuture(this);

  @override
  ImageStreamCompleter loadImage(_Photo key, ImageDecoderCallback decode) {
    starts++;
    return stream;
  }
}

void main() {
  final preview = find.byWidgetPredicate((widget) => widget is CustomPaint && widget.painter is SharpPreviewPainter);
  const retry = ValueKey('retry requested');
  const cell = Rect.fromLTWH(12, 0, 12, 12);
  late ui.Image pixels;

  setUp(() {
    pixels = _sheet();
    sharpPreviewCache.put(pixels, {sharpPreviewKey(LocalAssetStub.image1): cell});
  });

  tearDown(() {
    sharpPreviewCache.clear();
    pixels.dispose();
  });

  testWidgets('viewer borrows the tapped cell immediately and accepts a late original after offering retry', (
    tester,
  ) async {
    final provider = _Photo();
    await tester.pumpConsumerWidget(
      PhotoView(
        imageProvider: provider,
        index: 87,
        loadingBuilder: (_, _, _) => ViewerOpening(
          asset: LocalAssetStub.image1,
          retry: const SizedBox(key: retry),
        ),
      ),
      settle: false,
    );
    await tester.pump();
    expect(provider.starts, 1);
    expect(preview, findsOneWidget);
    final painter = tester.widget<CustomPaint>(preview).painter! as SharpPreviewPainter;
    expect(painter.cell.source, cell);
    sharpPreviewCache.clear();
    expect(painter.cell.image.debugDisposed, isFalse);
    await tester.pump(const Duration(milliseconds: 7950));
    expect(find.byKey(retry), findsNothing);
    await tester.pump(const Duration(milliseconds: 51));
    expect(find.byKey(retry), findsOneWidget);
    expect(find.byType(ImmichLoadingIndicator), findsNothing);
    provider.stream.deliver(pixels);
    await tester.pump();
    expect(find.byKey(retry), findsNothing);
    expect(find.byType(ViewerOpening), findsNothing);
    expect(painter.cell.image.debugDisposed, isTrue);
    expect(provider.starts, 1);
    expect(tester.takeException(), isNull);
    await tester.pumpWidget(const SizedBox.shrink());
    await provider.evict();
  });

  testWidgets('switching photo resets the timeout and immediately drops the old preview', (tester) async {
    await tester.pumpConsumerWidget(
      ViewerOpening(
        asset: LocalAssetStub.image1,
        retry: const SizedBox(key: retry),
      ),
      settle: false,
    );
    await tester.pump();
    final painter = tester.widget<CustomPaint>(preview).painter! as SharpPreviewPainter;
    await tester.pump(const Duration(seconds: 7));
    await tester.pumpConsumerWidget(
      ViewerOpening(
        asset: LocalAssetStub.image1.copyWith(id: 'another'),
        retry: const SizedBox(key: retry),
      ),
      settle: false,
    );
    await tester.pump(const Duration(seconds: 2));
    expect(painter.cell.image.debugDisposed, isTrue);
    expect(preview, findsNothing);
    expect(find.byKey(retry), findsNothing);
    expect(find.byType(ImmichLoadingIndicator), findsOneWidget);
    await tester.pump(const Duration(seconds: 6));
    expect(find.byKey(retry), findsOneWidget);
    await tester.pumpWidget(const SizedBox.shrink());
    expect(tester.binding.transientCallbackCount, 0);
  });

  testWidgets('sizing a frame releases it, including stale callbacks after swiping away', (tester) async {
    final first = _Photo();
    final next = _Photo();
    Widget viewer(_Photo provider) => MaterialApp(
      home: PhotoView(
        imageProvider: provider,
        index: 0,
        gaplessPlayback: false,
        loadingBuilder: (_, _, _) => const SizedBox(key: retry),
      ),
    );
    await tester.pumpWidget(viewer(first));
    final firstListener = first.stream.latest;
    final measurement = pixels.clone();
    firstListener.onImage(ImageInfo(image: measurement), false);
    expect(measurement.debugDisposed, isTrue);
    await tester.pumpWidget(viewer(next));
    expect(find.byKey(retry), findsOneWidget);
    final stale = pixels.clone();
    firstListener.onImage(ImageInfo(image: stale), false);
    firstListener.onError!(StateError('old photo'), StackTrace.current);
    await tester.pump();
    expect(stale.debugDisposed, isTrue);
    expect(find.byKey(retry), findsOneWidget);
    next.stream.deliver(pixels);
    await tester.pump();
    expect(find.byKey(retry), findsNothing);
    await tester.pumpWidget(const SizedBox.shrink());
    await first.evict();
    await next.evict();
    expect(tester.takeException(), isNull);
  });
}
