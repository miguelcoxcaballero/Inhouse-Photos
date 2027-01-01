import 'dart:async';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/widgets.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/infrastructure/loaders/image_request.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/presentation/widgets/images/local_image_provider.dart';
import 'package:immich_mobile/presentation/widgets/images/remote_image_provider.dart';
import 'package:immich_mobile/presentation/widgets/timeline/constants.dart';
import 'package:logging/logging.dart';

/// Providers are reusable cache keys. Each resolution needs its own
/// cancellable request, including when a cached key is reused after a tap.
class ImageLoader {
  static final _log = Logger('ImageLoader');
  final ImageProvider key;

  // A retry can already be in the cache while the previous widget is
  // detaching. Only the newest request may evict that cache entry.
  static final _active = <ImageProvider, ImageLoader>{};

  ImageLoader(this.key) {
    _active[key] = this;
  }

  void _release({required bool evict}) {
    if (!identical(_active[key], this)) {
      return;
    }
    _active.remove(key);
    if (evict) {
      PaintingBinding.instance.imageCache.evict(key);
    }
  }

  bool isCancelled = false;
  bool isFinished = false;
  ImageRequest? request;
  // A zoomed-out grid uses an atlas, not individual cached 320px
  // thumbnails. Do not start (or wait for) another thumbnail request before
  // the user-requested image. Reuse only an already decoded frame.
  ImageInfo? getInitialImage(ImageProvider provider) {
    final status = PaintingBinding.instance.imageCache.statusForKey(provider);
    if (status.pending || (!status.keepAlive && !status.live)) {
      return null;
    }
    final stream = provider.resolve(ImageConfiguration.empty);
    ImageInfo? frame;
    final listener = ImageStreamListener((image, synchronous) {
      if (synchronous) {
        frame = image;
      } else {
        image.dispose();
      }
    }, onError: (_, _) {});
    stream.addListener(listener);
    stream.removeListener(listener);
    return frame;
  }

  void Function()? _stopWaiting;

  // Future.timeout leaves a timer behind if a native request is cancelled
  // without sending a reply. Settle the wait on detach and release late frames.
  Future<R?> _bounded<R>(ImageRequest request, Future<R?> future, bool isFinal, void Function(R) dispose) {
    final result = Completer<R?>();
    final timer = Timer(Duration(seconds: isFinal ? 30 : 8), () {
      result.completeError(TimeoutException('Image request timed out'));
      request.cancel();
    });
    _stopWaiting = () {
      timer.cancel();
      if (!result.isCompleted) {
        result.complete(null);
      }
    };
    unawaited(
      future.then<void>(
        (frame) {
          timer.cancel();
          if (!result.isCompleted) {
            result.complete(frame);
          } else if (frame != null) {
            dispose(frame);
          }
        },
        onError: (Object error, StackTrace stack) {
          timer.cancel();
          if (!result.isCompleted) {
            result.completeError(error, stack);
          }
        },
      ),
    );
    return result.future.whenComplete(() => _stopWaiting = null);
  }

  Stream<ImageInfo> loadRequest(ImageRequest request, ImageDecoderCallback decode, {required bool isFinal}) async* {
    if (isCancelled) {
      this.request = null;
      return;
    }

    this.request = request;
    try {
      final image = await _bounded(request, request.load(decode), isFinal, (image) => image.dispose());
      if (!isCancelled && isFinal && image == null) {
        throw StateError('Image request completed without a frame');
      }
      if (isCancelled || image == null) {
        image?.dispose();
        return;
      }
      isFinished = isFinal;
      if (isFinal) {
        _release(evict: false);
      }
      yield image;
    } catch (e, stack) {
      if (isCancelled) {
        return;
      }
      if (isFinal) {
        isFinished = true;
        _release(evict: true);
        rethrow;
      }
      _log.warning('Non-fatal image load error', e, stack);
    } finally {
      this.request = null;
    }
  }

  Future<ui.Codec?> loadCodecRequest(ImageRequest request, {required bool isFinal}) async {
    if (isCancelled) {
      this.request = null;
      return null;
    }

    this.request = request;
    try {
      final codec = await _bounded(request, request.loadCodec(), isFinal, (codec) => codec.dispose());
      if (!isCancelled && isFinal && codec == null) {
        throw StateError('Image request completed without a codec');
      }
      if (isCancelled || codec == null) {
        codec?.dispose();
        return null;
      }
      isFinished = isFinal;
      if (isFinal) {
        _release(evict: false);
      }
      return codec;
    } catch (e) {
      if (isCancelled) {
        return null;
      }
      if (isFinal) {
        isFinished = true;
        _release(evict: true);
        rethrow;
      }
      return null;
    } finally {
      this.request = null;
    }
  }

  void cancel() {
    if (isCancelled || isFinished) {
      return;
    }
    isCancelled = true;
    _stopWaiting?.call();
    _release(evict: true);
    final request = this.request;
    if (request != null) {
      this.request = null;
      request.cancel();
    }
  }
}

ImageProvider getFullImageProvider(
  BaseAsset asset, {
  Size size = const Size(1080, 1920),
  bool edited = true,
  String? localFilePath,
  Size? remoteThumbnailSize,
}) {
  // Create new provider and cache it
  final ImageProvider provider;
  if (localFilePath != null) {
    provider = FileImage(File(localFilePath));
  } else if (_shouldUseLocalAsset(asset)) {
    final id = asset is LocalAsset ? asset.id : (asset as RemoteAsset).localId!;
    provider = LocalFullImageProvider(id: id, size: size, assetType: asset.type, isAnimated: asset.isAnimatedImage);
  } else {
    final String assetId;
    final String thumbhash;
    if (asset is LocalAsset && asset.hasRemote) {
      assetId = asset.remoteId!;
      thumbhash = "";
    } else if (asset is RemoteAsset) {
      assetId = asset.id;
      thumbhash = asset.thumbHash ?? "";
    } else {
      throw ArgumentError("Unsupported asset type: ${asset.runtimeType}");
    }
    provider = RemoteFullImageProvider(
      assetId: assetId,
      thumbhash: thumbhash,
      assetType: asset.type,
      isAnimated: asset.isAnimatedImage,
      edited: edited,
      thumbnailSize: remoteThumbnailSize,
    );
  }

  return provider;
}

ImageProvider? getThumbnailImageProvider(BaseAsset asset, {Size size = kThumbnailResolution, bool edited = true}) {
  if (_shouldUseLocalAsset(asset)) {
    final id = asset is LocalAsset ? asset.id : (asset as RemoteAsset).localId!;
    return LocalThumbProvider(id: id, size: size, assetType: asset.type);
  }

  final assetId = asset is RemoteAsset ? asset.id : (asset as LocalAsset).remoteId;
  final thumbhash = asset is RemoteAsset ? asset.thumbHash ?? "" : "";
  return assetId != null
      ? RemoteImageProvider.thumbnail(assetId: assetId, thumbhash: thumbhash, edited: edited, size: size)
      : null;
}

bool _shouldUseLocalAsset(BaseAsset asset) =>
    asset.hasLocal &&
    (!asset.hasRemote || !SettingsRepository.instance.appConfig.image.preferRemote) &&
    !asset.isEdited;
