import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/presentation/widgets/timeline/fixed/thumbnail_window.dart';

void main() {
  test('a 48-column viewport schedules bounded work and covers every cell', () {
    final panels = List.generate(26, (_) => ThumbnailWindow());
    const length = 48 * 4;
    final work = [for (final panel in panels) panel.take(length, 0).toList()];
    expect(work.expand((it) => it).length, 624);
    for (final (i, panel) in panels.indexed) {
      expect(panel.take(length, 24), isEmpty);
      while (panel.needsRefill(length, 12)) {
        work[i].addAll(panel.take(length, 12));
      }
      expect(work[i], List.generate(length, (index) => index));
    }
  });

  test('a stopped fling can refill a partial final panel without starvation', () {
    final panel = ThumbnailWindow();
    expect(panel.take(35, 0).length, 24);
    expect(panel.needsRefill(35, 13), isFalse);
    panel.restart();
    expect(panel.take(35, 8), List.generate(16, (i) => i));
    expect(panel.take(35, 0), List.generate(19, (i) => i + 16));
    expect(panel.needsRefill(35, 0), isFalse);
  });
}
