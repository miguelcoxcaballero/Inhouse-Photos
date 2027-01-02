import 'package:flutter/foundation.dart';
import 'package:freezed_annotation/freezed_annotation.dart';

part 'exif.model.freezed.dart';

@freezed
abstract class ExifInfo with _$ExifInfo {
  const ExifInfo._();

  const factory ExifInfo({
    int? assetId,
    int? fileSize,
    String? description,
    @Default(false) bool isFlipped,
    String? orientation,
    String? timeZone,
    DateTime? dateTimeOriginal,
    int? rating,
    int? width,
    int? height,

    // GPS
    double? latitude,
    double? longitude,
    String? city,
    String? state,
    String? country,

    // Camera related
    String? make,
    String? model,
    String? lens,
    double? f,
    double? mm,
    int? iso,
    double? exposureSeconds,
  }) = _ExifInfo;

  // Zero is a real coordinate on the equator / prime meridian. Missing GPS is
  // represented by null, never by an arbitrary point on the map.
  bool get hasCoordinates =>
      latitude != null &&
      longitude != null &&
      latitude!.isFinite &&
      longitude!.isFinite &&
      latitude!.abs() <= 90 &&
      longitude!.abs() <= 180;

  String get exposureTime {
    if (exposureSeconds == null || exposureSeconds! <= 0 || exposureSeconds!.isNaN) {
      return "";
    }
    if (exposureSeconds! < 1) {
      return "1/${(1.0 / exposureSeconds!).round()} s";
    }
    return "${exposureSeconds!.toStringAsFixed(1)} s";
  }

  String get fNumber => f == null ? "" : f!.toStringAsFixed(1);

  String get focalLength => mm == null ? "" : mm!.toStringAsFixed(3);
}
