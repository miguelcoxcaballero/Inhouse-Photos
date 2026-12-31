import 'dart:async';

import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/main.dart' show AppStartup;
import 'package:immich_mobile/pages/common/splash_screen.page.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline_placeholder.dart';

void main() {
  for (final brightness in Brightness.values) {
    testWidgets('first $brightness frame needs neither settings nor account data', (tester) async {
      tester.platformDispatcher.platformBrightnessTestValue = brightness;
      addTearDown(tester.platformDispatcher.clearPlatformBrightnessTestValue);
      final ready = Completer<Widget>();
      var starts = 0;
      Future<Widget> start() {
        starts++;
        return ready.future;
      }

      await tester.pumpWidget(AppStartup(initialize: start));
      expect(find.byType(LaunchPlaceholder), findsOneWidget);
      expect(find.bySemanticsLabel('Inhouse Photos'), findsOneWidget);
      expect(find.byType(Image), findsNothing);
      expect(find.byType(CustomPaint), findsWidgets);
      expect(find.byType(MaterialApp), findsNothing);
      expect(tester.takeException(), isNull);
      final surface = tester.widget<ColoredBox>(find.byType(ColoredBox).first).color;
      expect(ThemeData.estimateBrightnessForColor(surface), brightness);

      // Changing the window before the database opens must not start a
      // second migration or cause a visible blank frame.
      tester.view.physicalSize = const Size(840, 1320);
      addTearDown(tester.view.resetPhysicalSize);
      await tester.pumpWidget(AppStartup(initialize: start));
      await tester.pump(const Duration(seconds: 4));
      expect(find.byType(LaunchPlaceholder), findsOneWidget);
      expect(starts, 1);
      expect(tester.binding.hasScheduledFrame, isFalse);
      const library = SizedBox(key: ValueKey('current account'));
      ready.complete(library);
      await tester.pumpAndSettle();
      expect(find.byWidget(library), findsOneWidget);
      expect(find.byType(LaunchPlaceholder), findsNothing);
      expect(starts, 1);
    });
  }

  testWidgets('boot failures still reach the existing recovery screen', (tester) async {
    tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
      const MethodChannel('plugins.flutter.io/shared_preferences'),
      (call) async => call.method == 'getAll' ? <String, Object>{} : true,
    );
    await EasyLocalization.ensureInitialized();
    await tester.pumpWidget(AppStartup(initialize: () => throw StateError('test migration')));
    await tester.pumpAndSettle();
    final error = tester.widget<BootstrapErrorWidget>(find.byType(BootstrapErrorWidget));
    expect(error.error, contains('test migration'));
    expect(error.stack, isNotEmpty);
    expect(find.byType(LaunchPlaceholder), findsNothing);
  });
}
