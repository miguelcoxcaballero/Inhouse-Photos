/// Bound the number of per-cell futures, callbacks and native requests a
/// single panel can contribute. The metadata atlas is independent of this.
class ThumbnailWindow {
  static const capacity = 24;
  static const lowWatermark = capacity ~/ 2;
  int _cursor = 0;

  bool needsRefill(int length, int pending) => _cursor < length && pending <= lowWatermark;

  /// A resumed panel can already contain most of its cells. Only charge
  /// new requests against this frame's budget so the gaps fill immediately.
  Iterable<int> take(int length, int pending, {bool Function(int)? needed}) sync* {
    var available = capacity - pending;
    while (available > 0 && _cursor < length) {
      final index = _cursor++;
      if (needed == null || needed(index)) {
        available--;
        yield index;
      }
    }
  }

  void restart() => _cursor = 0;
}
