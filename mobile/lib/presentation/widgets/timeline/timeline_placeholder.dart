import 'package:flutter/material.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/widgets/common/immich_title_text.dart';

/// The first Flutter frame runs before localization, settings and account data
/// exist. Keep it synchronous. Do not read account thumbnails or trigger an
/// SVG asset load while the library is locked or an account is being restored.
class LaunchPlaceholder extends StatelessWidget {
  const LaunchPlaceholder({super.key});

  @override
  Widget build(BuildContext context) {
    final dark = MediaQuery.platformBrightnessOf(context) == Brightness.dark;
    final ink = dark ? const Color(0xffe3e3e3) : const Color(0xff1f1f1f);
    return Directionality(
      textDirection: TextDirection.ltr,
      child: ColoredBox(
        color: dark ? const Color(0xff131314) : Colors.white,
        child: DefaultTextStyle(
          style: TextStyle(color: ink),
          child: _PlaceholderLayout(label: 'Inhouse Photos', ink: ink),
        ),
      ),
    );
  }
}

/// MaterialApp builds a zero-size Localizations widget while asynchronous
/// delegates load. Flutter can only defer the very first frame, which Fotos
/// has already painted while opening the database. Keep that surface in place
/// until the localized builder has actually submitted a frame.
class LaunchHandoff extends StatefulWidget {
  const LaunchHandoff({super.key, required this.child});

  final Widget child;

  static Widget localized(BuildContext context, Widget? child) {
    if (child == null) {
      return const LaunchPlaceholder();
    }
    context.findAncestorStateOfType<_LaunchHandoffState>()?._onLocalized();
    return child;
  }

  @override
  State<LaunchHandoff> createState() => _LaunchHandoffState();
}

class _LaunchHandoffState extends State<LaunchHandoff> {
  bool _waiting = true;
  bool _scheduled = false;

  void _onLocalized() {
    if (_scheduled) {
      return;
    }
    _scheduled = true;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) {
        setState(() => _waiting = false);
      }
    });
  }

  @override
  Widget build(BuildContext context) => Stack(
    textDirection: TextDirection.ltr,
    fit: StackFit.expand,
    children: [if (_waiting) const LaunchPlaceholder(), widget.child],
  );
}

class TimelinePlaceholder extends StatelessWidget {
  const TimelinePlaceholder({super.key});

  @override
  Widget build(BuildContext context) =>
      _PlaceholderLayout(label: context.t.loading, ink: Theme.of(context).colorScheme.onSurface);
}

class _PlaceholderLayout extends StatelessWidget {
  const _PlaceholderLayout({required this.label, required this.ink});
  final String label;
  final Color ink;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      label: label,
      child: ExcludeSemantics(
        child: SafeArea(
          bottom: false,
          child: Column(
            children: [
              SizedBox(
                height: kToolbarHeight,
                child: Padding(
                  padding: const EdgeInsets.symmetric(horizontal: 16),
                  child: Row(
                    children: [
                      const CustomPaint(size: Size.square(34), painter: _Print()),
                      const SizedBox(width: 6),
                      Flexible(
                        child: FittedBox(
                          fit: BoxFit.scaleDown,
                          child: ImmichTitleText(fontSize: 19, color: ink),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
              Expanded(
                child: RepaintBoundary(
                  child: CustomPaint(painter: _GridPreview(ink), child: const SizedBox.expand()),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// The small tilted print in the app's SVG, drawn directly in the first frame.
class _Print extends CustomPainter {
  const _Print();

  @override
  void paint(Canvas canvas, Size size) {
    canvas.save();
    canvas.scale(size.width / 64);
    canvas.translate(32, 30.2);
    canvas.rotate(-0.13962634);
    canvas.translate(-54, -52);
    final paint = Paint();
    void box(Rect rect, double radius, Color color) {
      canvas.drawRRect(RRect.fromRectAndRadius(rect, Radius.circular(radius)), paint..color = color);
    }

    box(const Rect.fromLTWH(30, 27, 48, 55), 4, const Color(0x245A3A28));
    box(const Rect.fromLTWH(30.6, 25.6, 46.8, 52.8), 3, const Color(0xffebddd2));
    box(const Rect.fromLTWH(31, 26, 46, 52), 2.8, Colors.white);
    box(const Rect.fromLTWH(35, 30, 38, 37), 1.2, const Color(0xffff7f1f));
    canvas.drawCircle(const Offset(41.35, 39.65), 3.9, paint..color = const Color(0xffffc447));
    paint
      ..style = PaintingStyle.stroke
      ..strokeWidth = 3.8
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round
      ..color = Colors.white;
    canvas.drawPath(
      Path()
        ..moveTo(57.85, 50.15)
        ..lineTo(61.35, 46.65)
        ..lineTo(67.85, 53.15),
      paint,
    );
    canvas.drawPath(
      Path()
        ..moveTo(40.85, 59.65)
        ..lineTo(49.85, 50.65)
        ..lineTo(58.85, 59.65),
      paint..strokeWidth = 5.2,
    );
    canvas.restore();
  }

  @override
  bool shouldRepaint(_Print oldDelegate) => false;
}

/// Emulate the date headers and short final rows of the actual timeline.
/// A single paint pass does not register any animation or image listeners.
class _GridPreview extends CustomPainter {
  const _GridPreview(this.ink);
  final Color ink;

  @override
  void paint(Canvas canvas, Size size) {
    if (size.isEmpty || size.width < 12) {
      return;
    }
    canvas.save();
    canvas.clipRect(Offset.zero & size);
    final columns = (size.width / 126).round().clamp(3, 10);
    final edge = (size.width + 2) / columns;
    final paint = Paint();
    double top = 0;
    for (int group = 0; top < size.height; group++) {
      final count = group.isEven ? columns * 2 - 1 : columns * 3;
      final header = Rect.fromLTWH(16, top + 18, group.isEven ? 58 : 92, 12);
      canvas.drawRRect(
        RRect.fromRectAndRadius(header, const Radius.circular(6)),
        paint..color = ink.withValues(alpha: .12),
      );
      top += 46;
      for (int index = 0; index < count; index++) {
        final y = top + (index ~/ columns) * edge;
        if (y >= size.height) {
          break;
        }
        final shade = const [.067, .05, .061, .055, .07][(index + group) % 5];
        paint.color = ink.withValues(alpha: shade);
        canvas.drawRect(Rect.fromLTWH(edge * (index % columns), y, edge - 2, edge - 2), paint);
      }
      top += edge * (count / columns).ceil();
    }
    canvas.restore();
  }

  @override
  bool shouldRepaint(_GridPreview oldDelegate) => ink != oldDelegate.ink;
}
