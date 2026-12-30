import 'package:flutter/material.dart';
import 'package:immich_mobile/generated/translations.g.dart';

/// The session handoff and the first local query use the same inexpensive,
/// static surface. Never show a photo from disk before the account is ready.
class TimelinePlaceholder extends StatelessWidget {
  const TimelinePlaceholder({super.key});

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Semantics(
      label: context.t.loading,
      child: ExcludeSemantics(
        child: SafeArea(
          bottom: false,
          child: Column(
            children: [
              const SizedBox(
                height: 72,
                child: Padding(
                  padding: EdgeInsets.symmetric(horizontal: 18),
                  child: Row(
                    children: [
                      Icon(Icons.photo_outlined, size: 30),
                      SizedBox(width: 10),
                      Flexible(
                        child: FittedBox(child: Text('Inhouse Photos', style: TextStyle(fontSize: 21))),
                      ),
                    ],
                  ),
                ),
              ),
              Expanded(
                child: RepaintBoundary(
                  child: CustomPaint(
                    painter: _GridPreview(scheme.surfaceContainerHighest, scheme.surfaceContainerHigh),
                    child: const SizedBox.expand(),
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _GridPreview extends CustomPainter {
  const _GridPreview(this.first, this.second);
  final Color first;
  final Color second;

  @override
  void paint(Canvas canvas, Size size) {
    if (size.isEmpty) {
      return;
    }
    final edge = size.width / (size.width > 600 ? 6 : 3);
    final paint = Paint();
    for (int row = 0; row * edge < size.height; row++) {
      for (int column = 0; column * edge < size.width; column++) {
        paint.color = (row + column).isEven ? first : second;
        canvas.drawRect(Rect.fromLTWH(edge * column, edge * row, edge - 2, edge - 2), paint);
      }
    }
  }

  @override
  bool shouldRepaint(_GridPreview oldDelegate) => first != oldDelegate.first || second != oldDelegate.second;
}
