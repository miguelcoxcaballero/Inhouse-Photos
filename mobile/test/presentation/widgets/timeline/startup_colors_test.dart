import 'package:dynamic_color/samples.dart';
import 'package:dynamic_color/test_utils.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/constants/colors.dart';
import 'package:immich_mobile/domain/models/config/app_config.dart';
import 'package:immich_mobile/domain/models/config/theme_config.dart';
import 'package:immich_mobile/providers/infrastructure/settings.provider.dart';
import 'package:immich_mobile/providers/theme.provider.dart';
import 'package:immich_mobile/theme/color_scheme.dart';
import 'package:immich_mobile/theme/dynamic_theme.dart';
import 'package:immich_mobile/theme/theme_data.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  ImmichTheme resolve(ThemeConfig theme) {
    final container = ProviderContainer(overrides: [appConfigProvider.overrideWithValue(AppConfig(theme: theme))]);
    addTearDown(container.dispose);
    return container.read(immichThemeProvider);
  }

  tearDown(() async {
    DynamicColorTestingUtils.setMockDynamicColors();
    await DynamicTheme.fetchSystemPalette();
  });

  test('the default photo colors are independent of the Android wallpaper', () async {
    DynamicColorTestingUtils.setMockDynamicColors(corePalette: SampleCorePalettes.green);
    await DynamicTheme.fetchSystemPalette();
    expect(DynamicTheme.isAvailable, isTrue);
    final theme = resolve(const ThemeConfig());
    expect(theme, same(ImmichColorPreset.indigo.themeOfPreset));
    expect(theme.light.primary, immichBrandColorLight);
    expect(theme.dark.primary, immichBrandColorDark);
    expect(theme.light.surface, Colors.white);
    expect(theme.dark.surface, const Color(0xff131314));
  });

  test('choosing a system palette reuses it until the device changes its accent', () async {
    DynamicColorTestingUtils.setMockDynamicColors(corePalette: SampleCorePalettes.green);
    await DynamicTheme.fetchSystemPalette();
    const config = ThemeConfig(dynamicTheme: true);
    final first = resolve(config);
    expect(first, same(DynamicTheme.theme));
    expect(first, isNot(same(ImmichColorPreset.indigo.themeOfPreset)));
    await DynamicTheme.fetchSystemPalette();
    expect(resolve(config), same(first));

    DynamicColorTestingUtils.setMockDynamicColors(corePalette: SampleCorePalettes.orange);
    await DynamicTheme.fetchSystemPalette();
    expect(resolve(config).light.primary, isNot(first.light.primary));
    DynamicColorTestingUtils.setMockDynamicColors();
    await DynamicTheme.fetchSystemPalette();
    expect(DynamicTheme.isAvailable, isFalse);
    expect(resolve(config), same(ImmichColorPreset.indigo.themeOfPreset));
  });

  test('all color choices remain available and cache both brightnesses', () {
    for (final preset in ImmichColorPreset.values.reversed) {
      final theme = resolve(ThemeConfig(primaryColor: preset));
      expect(theme, same(preset.themeOfPreset));
      expect(theme.light.brightness, Brightness.light);
      expect(theme.dark.brightness, Brightness.dark);
      final neutral = resolve(ThemeConfig(primaryColor: preset, colorfulInterface: false));
      expect(neutral.light.primary, theme.light.primary);
      expect(neutral.dark.primary, theme.dark.primary);
      expect(neutral.light.surface, const Color(0xfff9f9f9));
      expect(preset.themeOfPreset, same(theme));
    }
  });
}
