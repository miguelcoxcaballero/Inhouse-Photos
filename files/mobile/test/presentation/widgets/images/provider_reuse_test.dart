import 'dart:async';
import 'dart:ffi';
import 'dart:ui' as ui;

import 'package:ffi/ffi.dart';
import 'package:flutter/painting.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/infrastructure/loaders/image_request.dart';
import 'package:immich_mobile/platform/local_image_api.g.dart';
import 'package:immich_mobile/platform/remote_image_api.g.dart';
import 'package:immich_mobile/presentation/widgets/images/local_image_provider.dart';
import 'package:immich_mobile/presentation/widgets/images/remote_image_provider.dart';
import 'package:immich_mobile/widgets/common/transparent_image.dart';

void main() {
  for (final remote in [false, true]) {
    final source = remote ? 'server' : 'phone';
    testWidgets('the $source codec owns its frames after native buffers are released', (tester) async {
      final messenger = tester.binding.defaultBinaryMessenger;
      final api = remote ? 'RemoteImageApi' : 'LocalImageApi';
      final channel = BasicMessageChannel<Object?>(
        'dev.flutter.pigeon.immich_mobile.$api.requestImage',
        remote ? RemoteImageApi.pigeonChannelCodec : LocalImageApi.pigeonChannelCodec,
      );
      var corrupt = true;
      messenger.setMockDecodedMessageHandler(channel, (_) async {
        final bytes = corrupt ? [12, 4, 192, 8] : kTransparentImage;
        final pointer = malloc<Uint8>(bytes.length);
        pointer.asTypedList(bytes.length).setAll(0, bytes);
        return [
          {'pointer': pointer.address, 'length': bytes.length},
        ];
      });
      ImageRequest request() => remote
          ? RemoteImageRequest(uri: 'https://pc.invalid/animation')
          : LocalImageRequest(localId: 'animated', size: const ui.Size.square(1), assetType: AssetType.image);
      await tester.runAsync(() async {
        await expectLater(request().loadCodec(), throwsA(anything));
        corrupt = false;
        final codec = (await request().loadCodec())!;
        try {
          final frame = await codec.getNextFrame();
          try {
            expect((frame.image.width, frame.image.height), (1, 1));
          } finally {
            frame.image.dispose();
          }
        } finally {
          codec.dispose();
        }
      });
    });

    testWidgets('a repeated $source request decodes the new frame', (tester) async {
      final messenger = tester.binding.defaultBinaryMessenger;
      final api = remote ? 'RemoteImageApi' : 'LocalImageApi';
      BasicMessageChannel<Object?> channel(String method) => BasicMessageChannel<Object?>(
        'dev.flutter.pigeon.immich_mobile.$api.$method',
        remote ? RemoteImageApi.pigeonChannelCodec : LocalImageApi.pigeonChannelCodec,
      );
      final abandoned = <int, Completer<Object?>>{};
      const repeats = 8;
      var count = 0;
      messenger.setMockDecodedMessageHandler(channel('requestImage'), (message) {
        final id = (message! as List)[1] as int;
        if (++count <= repeats) {
          return (abandoned[id] = Completer<Object?>()).future;
        }
        // The native API transfers this RGBA buffer to ImageRequest, which
        // frees it after the engine has copied it.
        final pixel = malloc<Uint8>(4);
        pixel.asTypedList(4).setAll(0, [196, 60, 12, 255]);
        return Future.value([
          {'pointer': pixel.address, 'width': 1, 'height': 1, 'rowBytes': 4},
        ]);
      });
      messenger.setMockDecodedMessageHandler(channel('cancelRequest'), (message) async {
        final id = (message! as List).first as int;
        abandoned.remove(id)?.complete([null]);
        return [null];
      });
      final ImageProvider provider = remote
          ? RemoteImageProvider(url: 'https://pc.invalid/reopen')
          : LocalThumbProvider(id: 'reopen', assetType: AssetType.image);
      for (var i = 0; i < repeats; i++) {
        final listener = ImageStreamListener((image, _) => image.dispose());
        final stream = provider.resolve(ImageConfiguration.empty)..addListener(listener);
        await tester.pump();
        stream.removeListener(listener);
        await tester.pump();
      }
      expect(abandoned, isEmpty);
      expect(count, repeats);
      final result = await tester.runAsync(() async {
        final loaded = Completer<ImageInfo>();
        final listener = ImageStreamListener((info, _) => loaded.complete(info), onError: loaded.completeError);
        final stream = provider.resolve(ImageConfiguration.empty)..addListener(listener);
        try {
          final info = await loaded.future.timeout(const Duration(seconds: 5));
          try {
            return (await info.image.toByteData(format: ui.ImageByteFormat.rawRgba))!.buffer.asUint8List();
          } finally {
            info.dispose();
          }
        } finally {
          stream.removeListener(listener);
          await provider.evict();
        }
      });
      expect(count, repeats + 1);
      expect(result, [196, 60, 12, 255]);
    });

    for (final overlapping in [false, true]) {
      final scenario = overlapping ? 'an overlapping retry' : 'leaving mid-request';
      testWidgets('a $source provider can load again after $scenario', (tester) async {
        final messenger = tester.binding.defaultBinaryMessenger;
        final api = remote ? 'RemoteImageApi' : 'LocalImageApi';
        BasicMessageChannel<Object?> channel(String method) => BasicMessageChannel<Object?>(
          'dev.flutter.pigeon.immich_mobile.$api.$method',
          remote ? RemoteImageApi.pigeonChannelCodec : LocalImageApi.pigeonChannelCodec,
        );
        final requests = <int, Completer<Object?>>{};
        final cancelled = <int>[];
        messenger.setMockDecodedMessageHandler(channel('requestImage'), (message) {
          final id = (message! as List)[1] as int;
          final result = Completer<Object?>();
          requests[id] = result;
          return result.future;
        });
        messenger.setMockDecodedMessageHandler(channel('cancelRequest'), (message) async {
          cancelled.add((message! as List).first as int);
          return [null];
        });
        final ImageProvider provider = remote
            ? RemoteImageProvider(url: 'https://pc.invalid/photo')
            : LocalThumbProvider(id: 'again', assetType: AssetType.image);
        final errors = <Object>[];
        final listener = ImageStreamListener((image, _) => image.dispose(), onError: (error, _) => errors.add(error));
        final first = provider.resolve(ImageConfiguration.empty)..addListener(listener);
        await tester.pump();
        expect(requests, hasLength(1));
        if (overlapping) {
          expect(await provider.evict(), isTrue);
        } else {
          first.removeListener(listener);
        }
        await tester.pump();
        expect(cancelled, overlapping ? isEmpty : [requests.keys.first]);
        final next = provider.resolve(ImageConfiguration.empty)..addListener(listener);
        await tester.pump();
        expect(requests, hasLength(2));
        if (overlapping) {
          first.removeListener(listener);
          await tester.pump();
          expect(cancelled, [requests.keys.first]);
          expect(PaintingBinding.instance.imageCache.statusForKey(provider).pending, isTrue);
        }
        requests.values.first.complete([null]);
        await tester.pump();
        expect(errors, isEmpty);
        expect(cancelled, hasLength(1));
        requests.values.last.complete([null]);
        await tester.pump();
        expect(errors.single, isA<StateError>());
        next.removeListener(listener);
        await tester.pump();
        expect(PaintingBinding.instance.imageCache.statusForKey(provider).pending, isFalse);
      });
    }
  }
}
