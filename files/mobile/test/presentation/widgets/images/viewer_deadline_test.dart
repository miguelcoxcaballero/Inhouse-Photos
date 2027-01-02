import 'dart:async';

import 'package:flutter/painting.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/infrastructure/loaders/image_request.dart';
import 'package:immich_mobile/presentation/widgets/images/image_provider.dart';
import 'package:immich_mobile/presentation/widgets/images/local_image_provider.dart';

class _Request extends Fake implements ImageRequest {
  late final result = Completer<ImageInfo?>();
  bool cancelled = false;

  @override
  Future<ImageInfo?> load(ImageDecoderCallback decode, {double scale = 1.0}) => result.future;

  @override
  void cancel() => cancelled = true;
}

void main() {
  late ImageLoader loader;
  late _Request request;

  setUp(() {
    request = _Request();
    loader = ImageLoader(LocalThumbProvider(id: 'test', assetType: AssetType.image));
  });

  Stream<ImageInfo> load() =>
      loader.loadRequest(request, PaintingBinding.instance.instantiateImageCodecWithSize, isFinal: true);

  testWidgets('a missing final frame is an error rather than a permanently pending image', (tester) async {
    request.result.complete(null);
    final check = expectLater(load().drain<void>(), throwsStateError);
    await tester.pump();
    await check;
    expect(loader.isFinished, isTrue);
  });

  testWidgets('unresponsive image request ends with a retryable timeout', (tester) async {
    final check = expectLater(load().drain<void>(), throwsA(isA<TimeoutException>()));
    await tester.pump();
    await tester.pump(const Duration(seconds: 31));
    await check;
    expect(request.cancelled, isTrue);
  });

  testWidgets('leaving the viewer settles the request and releases its deadline', (tester) async {
    final check = load().drain<void>();
    await tester.pump();
    loader.cancel();
    await tester.pump();
    await check;
    expect(request.cancelled, isTrue);
  });
}
