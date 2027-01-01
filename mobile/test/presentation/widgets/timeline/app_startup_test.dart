import 'dart:async';

import 'package:auto_route/auto_route.dart';
import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/main.dart' show AppStartup, photoRouterConfig;
import 'package:immich_mobile/pages/common/splash_screen.page.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline_placeholder.dart';

class _DelayedLocale extends LocalizationsDelegate<_DelayedLocale> {
  final ready = Completer<_DelayedLocale>();

  @override
  bool isSupported(Locale locale) => true;

  @override
  Future<_DelayedLocale> load(Locale locale) => ready.future;

  @override
  bool shouldReload(_DelayedLocale old) => false;
}

void main() {
  test('cached gallery opens without waiting for Wi-Fi or server probes', () async {
    final server = Completer<void>();
    var visible = 0;
    final loading = prepareStoredGallery(
      cached: true,
      current: () => true,
      show: () => visible++,
      selectEndpoint: () => server.future,
    );
    expect(visible, 1);
    expect(server.isCompleted, isFalse);
    server.complete();
    expect(await loading, isTrue);
    expect(visible, 1);
  });

  for (final cached in [false, true]) {
    test('a session change while checking the server stops startup (cached: $cached)', () async {
      final server = Completer<void>();
      var visible = 0;
      var active = true;
      final loading = prepareStoredGallery(
        cached: cached,
        current: () => active,
        show: () => visible++,
        selectEndpoint: () => server.future,
      );
      expect(visible, cached ? 1 : 0);
      active = false;
      server.complete();
      expect(await loading, isFalse);
      expect(visible, cached ? 1 : 0);
    });
  }

  test('when no account has been cached, wait to resolve the endpoint first', () async {
    final server = Completer<void>();
    var visible = 0;
    final loading = prepareStoredGallery(
      cached: false,
      current: () => true,
      show: () => visible++,
      selectEndpoint: () => server.future,
    );
    expect(visible, 0);
    server.complete();
    expect(await loading, isTrue);
    expect(visible, 1);
  });

  for (final brightness in Brightness.values) {
    testWidgets('retain a visible $brightness frame while Material waits for translations', (tester) async {
      tester.platformDispatcher.platformBrightnessTestValue = brightness;
      addTearDown(tester.platformDispatcher.clearPlatformBrightnessTestValue);
      final translations = _DelayedLocale();
      final ready = Completer<Widget>();
      await tester.pumpWidget(AppStartup(initialize: () => ready.future));
      expect(find.byType(LaunchPlaceholder), findsOneWidget);
      ready.complete(
        LaunchHandoff(
          child: MaterialApp(
            builder: LaunchHandoff.localized,
            localizationsDelegates: [translations],
            home: const Scaffold(body: Text('Ready')),
          ),
        ),
      );
      await tester.pump();
      await tester.pump(const Duration(milliseconds: 600));
      expect(find.byType(MaterialApp), findsOneWidget);
      expect(find.byType(LaunchPlaceholder), findsOneWidget);
      expect(find.bySemanticsLabel('Inhouse Photos'), findsOneWidget);
      expect(find.byType(Image), findsNothing);
      expect(find.text('Ready'), findsNothing);
      await tester.pump(const Duration(seconds: 3));
      expect(find.byType(LaunchPlaceholder), findsOneWidget);
      expect(tester.binding.hasScheduledFrame, isFalse);
      translations.ready.complete(translations);
      await tester.pumpAndSettle();
      expect(find.byType(LaunchPlaceholder), findsNothing);
      expect(find.text('Ready'), findsOneWidget);
      expect(tester.takeException(), isNull);
    });
  }

  testWidgets('a slow initial route never replaces the startup grid with an empty surface', (tester) async {
    final resolved = Completer<DeepLink>();
    final router = RootStackRouter.build(
      routes: [
        AutoRoute(
          initial: true,
          page: PageInfo('TestRoute', builder: (_) => const Scaffold(body: Text('Ready'))),
        ),
      ],
    );
    addTearDown(router.dispose);
    final config = photoRouterConfig(router, deepLinkBuilder: (_) => resolved.future, navigatorObservers: () => []);
    await tester.pumpWidget(AppStartup(initialize: () async => MaterialApp.router(routerConfig: config)));
    expect(find.byType(LaunchPlaceholder), findsOneWidget);
    await tester.pump();
    await tester.pump(const Duration(seconds: 2));
    expect(find.byType(MaterialApp), findsOneWidget);
    expect(find.byType(LaunchPlaceholder), findsOneWidget);
    expect(find.byType(Image), findsNothing);
    expect(find.text('Ready'), findsNothing);
    resolved.complete(DeepLink.defaultPath);
    await tester.pumpAndSettle();
    expect(find.byType(LaunchPlaceholder), findsNothing);
    expect(find.text('Ready'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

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
