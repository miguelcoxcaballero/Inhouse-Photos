import 'dart:async';

import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/services/timeline.service.dart';

/// A dense panel can outlive the timeline's navigation window. The tapped
/// asset is already available, even when getAssetSafe cannot see that row.
class ViewerAssetSlot {
  ViewerAssetSlot(this.timeline, this.onSettled);

  final TimelineService timeline;
  final void Function() onSettled;
  int _generation = 0;
  BaseAsset? asset;
  bool failed = false;

  void select(int index, {BaseAsset? tapped}) {
    final generation = ++_generation;
    failed = false;
    asset = tapped ?? timeline.getAssetSafe(index);
    if (asset == null) {
      unawaited(_resolve(index, generation));
    }
  }

  Future<void> _resolve(int index, int generation) async {
    BaseAsset? result;
    try {
      result = await timeline.getAssetAsync(index).timeout(const Duration(seconds: 8));
    } catch (_) {
      // A stale index, a slow database or a removed file can all be retried.
    }
    if (generation != _generation) {
      return;
    }
    asset = result;
    failed = result == null;
    onSettled();
  }

  void dispose() => _generation++;
}
