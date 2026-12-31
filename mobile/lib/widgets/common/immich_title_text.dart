import 'package:flutter/material.dart';

class ImmichTitleText extends StatelessWidget {
  final double fontSize;
  final Color? color;

  const ImmichTitleText({super.key, this.fontSize = 32, this.color});

  @override
  Widget build(BuildContext context) {
    return Text.rich(
      TextSpan(
        children: [
          TextSpan(
            text: 'inhouse',
            style: TextStyle(
              fontFamily: 'Comfortaa',
              fontWeight: FontWeight.w700,
              fontSize: fontSize * .94,
              letterSpacing: -fontSize * .025,
              color: color ?? Theme.of(context).colorScheme.onSurface,
            ),
          ),
          const TextSpan(text: ' Photos'),
        ],
      ),
      maxLines: 1,
      semanticsLabel: 'Inhouse Photos',
      textDirection: TextDirection.ltr,
      style: TextStyle(
        fontFamily: 'GoogleSans',
        fontSize: fontSize,
        fontWeight: FontWeight.w400,
        letterSpacing: -fontSize * .035,
        color: color ?? Theme.of(context).colorScheme.onSurfaceVariant,
      ),
    );
  }
}
