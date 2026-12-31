import 'dart:collection';

import 'package:flutter/scheduler.dart';

/// The per-row limit alone still allows 29 panels to schedule 696 callbacks
/// in a frame at 48 columns. Share one budget across the whole viewport. The
/// cell under a tap and its full-resolution viewer never enter this queue.
class ThumbnailFrames {
  ThumbnailFrames({this.panelsPerFrame = 3}) : assert(panelsPerFrame > 0);

  final int panelsPerFrame;
  final _panels = LinkedHashMap<Object, void Function()>.identity();
  int? _frame;
  bool _draining = false;

  bool contains(Object panel) => _panels.containsKey(panel);

  void schedule(Object panel, void Function() fill) {
    // A second notification before the next frame replaces stale work but
    // does not move an older request to the back.
    _panels[panel] = fill;
    _requestFrame();
  }

  void cancel(Object panel) {
    _panels.remove(panel);
    final frame = _frame;
    if (_panels.isEmpty && frame != null) {
      SchedulerBinding.instance.cancelFrameCallbackWithId(frame);
      _frame = null;
    }
  }

  void _requestFrame() {
    if (_frame != null || _draining || _panels.isEmpty) {
      return;
    }
    _frame = SchedulerBinding.instance.scheduleFrameCallback(_drain);
  }

  void _drain(Duration timeStamp) {
    _frame = null;
    _draining = true;
    try {
      // Snapshot the front only. Refills scheduled inside a callback must
      // yield to the next frame, even if the panel is alone on screen.
      final current = _panels.keys.take(panelsPerFrame).toList(growable: false);
      for (final key in current) {
        _panels.remove(key)?.call();
      }
    } finally {
      _draining = false;
      _requestFrame();
    }
  }
}
