/// Bound the number of per-cell futures, callbacks and native requests a
/// single panel can contribute. The metadata atlas is independent of this.
class ThumbnailWindow {
  static const capacity = 24;
  static const lowWatermark = capacity ~/ 2;
  int _cursor = 0;

  bool needsRefill(int length, int pending) => _cursor < length && pending <= lowWatermark;

  Iterable<int> take(int length, int pending) sync* {
    final available = capacity - pending;
    for (var i = 0; i < available && _cursor < length; i++) {
      yield _cursor++;
    }
  }

  void restart() => _cursor = 0;
}
