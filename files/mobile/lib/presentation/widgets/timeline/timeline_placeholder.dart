import 'package:flutter/material.dart';
import 'package:immich_mobile/generated/translations.g.dart';

/// The first Flutter frame runs before localization, settings and account data
/// exist. Use only system appearance and brand colors on this surface.
class LaunchPlaceholder extends StatelessWidget {
  const LaunchPlaceholder({super.key});

  @override
  Widget build(BuildContext context) {
    final dark = MediaQuery.platformBrightnessOf(context) == Brightness.dark;
    return Directionality(
      textDirection: TextDirection.ltr,
      child: ColoredBox(
        color: dark ? const Color(0xff131313) : const Color(0xfff5f5f0),
        child: DefaultTextStyle(
          style: TextStyle(color: dark ? const Color(0xfff8f0eb) : const Color(0xff292522)),
          child: IconTheme(
            data: IconThemeData(color: dark ? const Color(0xfff0a36d) : const Color(0xffab430b)),
            child: _PlaceholderLayout(
              label: 'Inhouse Photos',
              preview: dark
                  ? const _GridPreview(Color(0xff302c29), Color(0xff272523))
                  : const _GridPreview(Color(0xffe7e1db), Color(0xffeee9e3)),
            ),
          ),
        ),
      ),
    );
  }
}

/// The session handoff and the first local query use the same inexpensive,
/// static surface. Never show a photo from disk before the account is ready.
class TimelinePlaceholder extends StatelessWidget {
  const TimelinePlaceholder({super.key});

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return _PlaceholderLayout(
      label: context.t.loading,
      preview: _GridPreview(scheme.surfaceContainerHighest, scheme.surfaceContainerHigh),
    );
  }
}

class _PlaceholderLayout extends StatelessWidget {
  const _PlaceholderLayout({required this.label, required this.preview});
  final String label;
  final _GridPreview preview;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      label: label,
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
                  child: CustomPaint(painter: preview, child: const SizedBox.expand()),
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
    if (size.isEmpty || size.width < 6) {
      return;
    }
    canvas.save();
    canvas.clipRect(Offset.zero & size);
    final columns = size.width > 600 ? 6 : 3;
    final edge = size.width / columns;
    final paint = Paint();
    for (int row = 0; row * edge < size.height; row++) {
      for (int column = 0; column < columns; column++) {
        paint.color = (row + column).isEven ? first : second;
        canvas.drawRect(Rect.fromLTWH(edge * column, edge * row, edge - 2, edge - 2), paint);
      }
    }
    canvas.restore();
  }

  @override
  bool shouldRepaint(_GridPreview oldDelegate) => first != oldDelegate.first || second != oldDelegate.second;
}
