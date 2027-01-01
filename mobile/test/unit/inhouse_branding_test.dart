import 'dart:io';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:immich_mobile/widgets/common/immich_title_text.dart';
import 'package:immich_mobile/generated/codegen_loader.g.dart';

void main() {
  test('light and dark runtime SVG logos use the app icon palette only', () {
    for (final path in ['assets/inhouse-photos-logo.svg', 'assets/inhouse-photos-logo-light.svg']) {
      final svg = File(path).readAsStringSync();
      final colors = RegExp(r'#[0-9A-Fa-f]{6}').allMatches(svg).map((match) => match.group(0)!.toUpperCase()).toSet();
      expect(colors, {'#FF7F1F', '#FFFFFF', '#FFC447', '#EBDDD2', '#5A3A28'}, reason: path);
      // Inside the app the logo is only the tilted print, without the icon's white tile.
      expect(svg, isNot(contains('width="72" height="72"')), reason: path);
      expect(svg, contains('rotate(-8 54 52)'), reason: path);
    }
  });

  test('the native window and a pending route both keep a visible startup surface', () {
    for (final variant in ['values', 'values-night', 'values-v31', 'values-night-v31']) {
      final styles = File('android/app/src/main/res/$variant/styles.xml').readAsStringSync();
      final normal = styles.split('name="NormalTheme"').last.split('</style>').first;
      expect(normal, contains('name="android:windowBackground">@drawable/launch_background'), reason: variant);
    }
    final main = File('lib/main.dart').readAsStringSync();
    expect(main, contains('placeholder: (_) => const LaunchPlaceholder()'));
  });

  test('Android 12 uses the dedicated 1152px safe-area splash asset', () {
    final bytes = File('assets/inhouse-photos-splash-android12.png').readAsBytesSync();
    final header = ByteData.sublistView(bytes);
    expect(header.getUint32(16), 1152);
    expect(header.getUint32(20), 1152);

    final pubspec = File('pubspec.yaml').readAsStringSync();
    final generator = File('scripts/generate_inhouse_brand_assets.ps1').readAsStringSync();
    expect(RegExp('inhouse-photos-splash-android12.png').allMatches(pubspec), hasLength(2));
    expect(generator, contains("'assets\\inhouse-photos-splash-android12.png' 1152 0.48 'print'"));
  });

  test('startup handoff and first timeline load do not render a second logo loader', () {
    final splash = File('lib/pages/common/splash_screen.page.dart').readAsStringSync();
    final timeline = File('lib/presentation/pages/dev/main_timeline.page.dart').readAsStringSync();
    final login = File('lib/widgets/forms/login/login_form.dart').readAsStringSync();

    expect(splash, contains('Scaffold(body: TimelinePlaceholder())'));
    expect(timeline, contains('loadingWidget: const TimelinePlaceholder()'));
    expect(login, isNot(contains('logoAnimationController')));
  });

  testWidgets('login wordmark includes both parts at a narrow width', (tester) async {
    await tester.pumpWidget(
      const MaterialApp(
        home: Center(
          child: SizedBox(
            width: 210,
            child: FittedBox(fit: BoxFit.scaleDown, child: ImmichTitleText()),
          ),
        ),
      ),
    );
    expect(find.byType(ImmichTitleText), findsOneWidget);
    final title = tester.widget<Text>(find.descendant(of: find.byType(ImmichTitleText), matching: find.byType(Text)));
    expect(title.textSpan!.toPlainText(), 'inhouse Photos');
    expect(title.semanticsLabel, 'Inhouse Photos');
    expect(tester.takeException(), isNull);
  });

  test('backup quality labels are bundled instead of exposing translation keys', () {
    for (final locale in ['en', 'es']) {
      final translations = CodegenLoader.mapLocales[locale]!;
      for (final key in [
        'backup_quality',
        'backup_quality_storage_saver',
        'backup_quality_estimated_savings',
        'backup_original_size',
        'backup_compressed_size',
        'backup_compression_stage',
        'backup_upload_stage',
      ]) {
        expect(translations[key], isNot(key), reason: '$locale: $key');
      }
    }
    expect(File('lib/main.dart').readAsStringSync(), contains('useFallbackTranslations: true'));
  });

  test('upload details expose separate compression and upload progress', () {
    final details = File('lib/pages/backup/drift_upload_detail.page.dart').readAsStringSync();
    final processor = File(
      'android/app/src/main/kotlin/app/alextran/immich/BackupMediaProcessorPlugin.kt',
    ).readAsStringSync();

    expect(details, contains('item.preparationProgress'));
    expect(details, contains('item.originalFileSize'));
    expect(details, contains('backup_compressed_size'));
    expect(details, contains('backup_upload_stage'));
    expect(processor, contains('ProgressHolder'));
    expect(processor, contains('emitProgress(operationId'));
  });

  test('empty upload slots keep the same height as active slots', () {
    final details = File('lib/pages/backup/drift_upload_detail.page.dart').readAsStringSync();

    expect(details, contains('static const double _uploadCardContentHeight'));
    expect(RegExp('_uploadCardContentHeight').allMatches(details).length, greaterThanOrEqualTo(3));
  });

  test('backup quality savings uses a flat settings layout', () {
    final settings = File('lib/widgets/settings/backup_settings/drift_backup_settings.dart').readAsStringSync();
    final summary = settings.substring(
      settings.indexOf('class _SavingsSummary'),
      settings.indexOf('class _BackupStorageEstimate'),
    );

    expect(summary, isNot(contains('LinearGradient')));
    expect(summary, isNot(contains('boxShadow')));
    expect(summary, isNot(contains('auto_awesome')));
    expect(summary, isNot(contains('Border.all')));
    expect(summary, contains('const Divider(height: 1)'));
  });
}
