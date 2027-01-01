import 'dart:convert';

import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:immich_mobile/constants/locales.dart';
import 'package:immich_mobile/generated/codegen_loader.g.dart';
import 'package:immich_mobile/services/pairing.service.dart';
import 'package:immich_mobile/widgets/forms/login/pairing_login.dart';

Widget _localized({required Widget home, Locale locale = const Locale('en')}) {
  return EasyLocalization(
    supportedLocales: const [Locale('en'), Locale('es')],
    path: translationsPath,
    startLocale: locale,
    saveLocale: false,
    fallbackLocale: const Locale('en'),
    useFallbackTranslations: true,
    assetLoader: const CodegenLoader(),
    child: Builder(
      builder: (context) => MaterialApp(
        locale: context.locale,
        localizationsDelegates: context.localizationDelegates,
        supportedLocales: context.supportedLocales,
        home: home,
      ),
    ),
  );
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUpAll(() async {
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger.setMockMethodCallHandler(
      const MethodChannel('plugins.flutter.io/shared_preferences'),
      (call) async => call.method == 'getAll' ? <String, Object>{} : true,
    );
    await EasyLocalization.ensureInitialized();
  });

  testWidgets('Spanish setup uses the same two actions as the Windows manager', (tester) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = const Size(320, 640);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      ProviderScope(
        child: _localized(
          locale: const Locale('es'),
          home: Scaffold(
            body: PairingLogin(onManual: () {}, onRedeemed: (_, _) async {}),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
    expect(find.text('En el PC, pulsa «Conectar móvil».'), findsOneWidget);
    expect(find.text('Escanear QR'), findsOneWidget);
    expect(find.text('Usar contraseña'), findsOneWidget);
    expect(find.byType(TextField), findsNothing);
    expect(find.byType(FilledButton), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('QR scanning is primary and manual sign-in remains available', (tester) async {
    var manualSelected = false;
    await tester.pumpWidget(
      ProviderScope(
        child: _localized(
          home: Scaffold(
            body: PairingLogin(onManual: () => manualSelected = true, onRedeemed: (_, _) async {}),
          ),
        ),
      ),
    );

    await tester.pumpAndSettle();
    expect(find.text('Scan QR code'), findsOneWidget);
    expect(find.text('Use a password'), findsOneWidget);
    await tester.tap(find.text('Use a password'));
    expect(manualSelected, isTrue);
  });

  testWidgets('deep link shows the server for confirmation before claiming', (tester) async {
    final invite = PairingInvite.parse(
      '$pairingServerOrigin/vincular#origin=${Uri.encodeComponent('https://photos.example.com')}&invite=${List.filled(43, 'A').join()}',
    )!;
    await tester.pumpWidget(
      ProviderScope(
        overrides: [pendingPairingInviteProvider.overrideWith((ref) => invite)],
        child: _localized(
          home: Scaffold(
            body: PairingLogin(onManual: () {}, onRedeemed: (_, _) async {}),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('Connect to this server?'), findsOneWidget);
    expect(find.text('https://photos.example.com'), findsOneWidget);
    expect(find.text('Continue'), findsOneWidget);
  });

  testWidgets('claim displays PC, account, and matching code before phone approval', (tester) async {
    final invite = PairingInvite.parse('https://photos.example.com/vincular#invite=${List.filled(43, 'A').join()}')!;
    final client = MockClient((request) async {
      expect(request.url.path, '/api/auth/pairing/claim');
      return http.Response(
        jsonEncode({
          'claimToken': List.filled(43, 'B').join(),
          'code': '123456',
          'accountName': 'Test Person',
          'accountEmail': 'person@example.com',
          'pcDeviceName': 'Chrome on Windows',
          'expiresAt': '2099-01-01T00:00:00.000Z',
        }),
        200,
      );
    });
    addTearDown(client.close);
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          pendingPairingInviteProvider.overrideWith((ref) => invite),
          pairingServiceProvider.overrideWith((ref) => PairingService(client)),
        ],
        child: _localized(
          home: Scaffold(
            body: PairingLogin(onManual: () {}, onRedeemed: (_, _) async {}),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
    await tester.tap(find.text('Continue'));
    await tester.pumpAndSettle();

    expect(find.text('photos.example.com'), findsOneWidget);
    expect(find.text('Chrome on Windows'), findsOneWidget);
    expect(find.text('Test Person'), findsOneWidget);
    expect(find.text('person@example.com'), findsOneWidget);
    expect(find.text('123456'), findsOneWidget);
    expect(find.text('Yes, connect'), findsOneWidget);
  });

  testWidgets('redeem hands the selected server origin to the auth callback', (tester) async {
    final invite = PairingInvite.parse('https://photos.example.com/vincular#invite=${List.filled(43, 'A').join()}')!;
    final client = MockClient((request) async {
      switch (request.url.pathSegments.last) {
        case 'claim':
          return http.Response(
            jsonEncode({
              'claimToken': List.filled(43, 'B').join(),
              'code': '123456',
              'accountName': 'Test Person',
              'accountEmail': 'person@example.com',
              'pcDeviceName': 'Chrome on Windows',
              'expiresAt': '2099-01-01T00:00:00.000Z',
            }),
            200,
          );
        case 'phone-confirm':
        case 'phone-status':
          return http.Response(jsonEncode({'status': 'ready', 'expiresAt': '2099-01-01T00:00:00.000Z'}), 200);
        case 'redeem':
          return http.Response(jsonEncode({'accessToken': 'fresh-session-token'}), 200);
      }
      return http.Response('', 404);
    });
    addTearDown(client.close);
    Uri? redeemedOrigin;
    String? redeemedToken;
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          pendingPairingInviteProvider.overrideWith((ref) => invite),
          pairingServiceProvider.overrideWith((ref) => PairingService(client)),
        ],
        child: _localized(
          home: Scaffold(
            body: PairingLogin(
              onManual: () {},
              onRedeemed: (token, origin) async {
                redeemedToken = token;
                redeemedOrigin = origin;
              },
            ),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
    await tester.tap(find.text('Continue'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Yes, connect'));
    for (var index = 0; index < 5 && redeemedOrigin == null; index++) {
      await tester.pump(const Duration(milliseconds: 50));
    }

    expect(redeemedToken, 'fresh-session-token');
    expect(redeemedOrigin.toString(), 'https://photos.example.com');
  });
}
