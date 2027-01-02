import 'dart:async';
import 'dart:ffi';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:ffi/ffi.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/providers/infrastructure/platform.provider.dart';

part 'local_image_request.dart';
part 'remote_image_request.dart';
part 'thumbhash_image_request.dart';

abstract class ImageRequest {
  static int _nextRequestId = 0;

  final int requestId = _nextRequestId++;
  bool _isCancelled = false;

  // ignore: unused-code
  bool get isCancelled => _isCancelled;

  ImageRequest();

  Future<ImageInfo?> load(ImageDecoderCallback decode, {double scale = 1.0});

  Future<ui.Codec?> loadCodec();

  void cancel() {
    if (_isCancelled) {
      return;
    }
    _isCancelled = true;
    return _onCancelled();
  }

  void _onCancelled();

  Future<ui.Codec?> _codecFromPlatformImage(
    int address,
    int length, {
    ui.Size? decodeSize,
    ({int width, int height, int rowBytes})? raw,
  }) async {
    final pointer = Pointer<Uint8>.fromAddress(address);
    final ui.ImmutableBuffer buffer;
    try {
      if (_isCancelled) {
        return null;
      }
      buffer = await ImmutableBuffer.fromUint8List(pointer.asTypedList(length));
    } finally {
      malloc.free(pointer);
    }

    final ui.ImageDescriptor descriptor;
    try {
      if (_isCancelled) {
        return null;
      }
      descriptor = raw == null
          ? await ui.ImageDescriptor.encoded(buffer)
          : ui.ImageDescriptor.raw(
              buffer,
              width: raw.width,
              height: raw.height,
              rowBytes: raw.rowBytes,
              pixelFormat: ui.PixelFormat.rgba8888,
            );
    } finally {
      buffer.dispose();
    }

    ui.Codec? codec;
    try {
      if (_isCancelled) {
        return null;
      }
      final target = _targetSize(descriptor.width, descriptor.height, decodeSize);
      codec = await descriptor.instantiateCodec(targetWidth: target?.$1, targetHeight: target?.$2);
      if (_isCancelled) {
        codec.dispose();
        codec = null;
        return null;
      }
      return _PlatformImageCodec(codec, descriptor);
    } finally {
      if (codec == null) {
        descriptor.dispose();
      }
    }
  }

  Future<ui.FrameInfo?> _firstFrame(ui.Codec? codec) async {
    if (codec == null) {
      return null;
    }
    final ui.FrameInfo frame;
    try {
      if (_isCancelled) {
        return null;
      }
      frame = await codec.getNextFrame();
    } finally {
      codec.dispose();
    }
    if (_isCancelled) {
      frame.image.dispose();
      return null;
    }
    return frame;
  }

  Future<ui.FrameInfo?> _fromEncodedPlatformImage(int address, int length, {ui.Size? decodeSize}) async {
    return _firstFrame(await _codecFromPlatformImage(address, length, decodeSize: decodeSize));
  }

  (int, int)? _targetSize(int width, int height, ui.Size? decodeSize) {
    if (width <= 0 || height <= 0 || decodeSize == null || decodeSize.width <= 0 || decodeSize.height <= 0) {
      return null;
    }

    final scale = math.max(decodeSize.width / width, decodeSize.height / height);
    if (scale >= 1) {
      return null;
    }

    return ((width * scale).ceil(), (height * scale).ceil());
  }

  Future<ui.FrameInfo?> _fromDecodedPlatformImage(int address, int width, int height, int rowBytes) async {
    return _firstFrame(
      await _codecFromPlatformImage(
        address,
        rowBytes * height,
        raw: (width: width, height: height, rowBytes: rowBytes),
      ),
    );
  }
}

// Disposing the descriptor immediately after instantiateCodec can invalidate
// the very first frame. Keep it alive until the still or animation is done.
class _PlatformImageCodec implements ui.Codec {
  final ui.Codec _codec;
  final ui.ImageDescriptor _descriptor;

  _PlatformImageCodec(this._codec, this._descriptor);

  @override
  int get frameCount => _codec.frameCount;

  @override
  int get repetitionCount => _codec.repetitionCount;

  @override
  Future<ui.FrameInfo> getNextFrame() => _codec.getNextFrame();

  @override
  void dispose() {
    try {
      _codec.dispose();
    } finally {
      _descriptor.dispose();
    }
  }
}
