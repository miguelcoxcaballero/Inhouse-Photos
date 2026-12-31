import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/presentation/widgets/timeline/fixed/thumbnail_frames.dart';
import 'package:immich_mobile/presentation/widgets/timeline/fixed/thumbnail_window.dart';

void main() {
  testWidgets('a screen of 29 panels shares one frame budget and every cell gets a turn', (tester) async {
    final queue = ThumbnailFrames();
    final windows = List.generate(29, (_) => ThumbnailWindow());
    final seen = List.generate(29, (_) => <int>[]);
    void fill(int panel) {
      final window = windows[panel];
      seen[panel].addAll(window.take(192, 0));
      if (window.needsRefill(192, 0)) {
        queue.schedule(window, () => fill(panel));
      }
    }

    for (var i = 0; i < windows.length; i++) {
      queue.schedule(windows[i], () => fill(i));
    }
    var count = 0;
    for (var frame = 0; frame < 80 && count < 29 * 192; frame++) {
      await tester.pump(const Duration(milliseconds: 16));
      final next = seen.fold<int>(0, (total, cells) => total + cells.length);
      expect(next - count, inInclusiveRange(1, 3 * ThumbnailWindow.capacity));
      count = next;
      if (frame == 9) {
        expect(seen.every((panel) => panel.isNotEmpty), isTrue);
      }
    }
    for (final indexes in seen) {
      expect(indexes, List.generate(192, (index) => index));
    }
    expect(tester.binding.transientCallbackCount, 0);
  });

  testWidgets('a panel that refills itself cannot consume the frame or keep it scheduled after dispose', (
    tester,
  ) async {
    final queue = ThumbnailFrames();
    final owner = Object();
    var calls = 0;
    void refill() {
      calls++;
      queue.schedule(owner, refill);
    }

    queue.schedule(owner, refill);
    await tester.pump();
    expect(calls, 1);
    expect(queue.contains(owner), isTrue);
    queue.cancel(owner);
    expect(tester.binding.transientCallbackCount, 0);
    await tester.pump();
    expect(calls, 1);
  });

  testWidgets('zoom, teardown and repeated signals cancel or replace stale work during a batch', (tester) async {
    final queue = ThumbnailFrames();
    final owner = Object();
    final previous = Object();
    final kept = Object();
    final results = <int>[];
    queue.schedule(owner, () => results.add(-1));
    queue.schedule(previous, () => results.add(-2));
    queue.schedule(kept, () => results.add(2));
    queue.schedule(owner, () {
      results.add(1);
      queue.cancel(previous);
    });
    await tester.pump();
    expect(results, [1, 2]);
    expect(tester.binding.transientCallbackCount, 0);
  });
}
