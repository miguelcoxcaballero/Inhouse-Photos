import 'package:flutter/material.dart';
import 'package:dynamic_color/dynamic_color.dart';

import 'package:immich_mobile/theme/theme_data.dart';
import 'package:immich_mobile/utils/debug_print.dart';

abstract final class DynamicTheme {
  const DynamicTheme._();

  static Color? _seed;
  static ImmichTheme? _theme;

  // Method to fetch dynamic system colors
  static Future<void> fetchSystemPalette() async {
    try {
      final corePalette = await DynamicColorPlugin.getCorePalette();
      final next = corePalette?.toColorScheme().primary;
      if (_seed != next) {
        _seed = next;
        _theme = null;
      }
    } catch (error) {
      dPrint(() => 'dynamic_color: Failed to obtain core palette: $error');
    }
  }

  static bool get isAvailable => _seed != null;

  // Getting an Android accent is cheap. Only generate the full palettes
  // when the user has chosen to use system colors.
  static ImmichTheme? get theme {
    final seed = _seed;
    if (seed == null) {
      return null;
    }
    // Regenerate surface containers from the primary as before.
    return _theme ??= ImmichTheme(
      light: ColorScheme.fromSeed(
        seedColor: seed,
        brightness: Brightness.light,
        dynamicSchemeVariant: DynamicSchemeVariant.fidelity,
      ),
      dark: ColorScheme.fromSeed(
        seedColor: seed,
        brightness: Brightness.dark,
        dynamicSchemeVariant: DynamicSchemeVariant.fidelity,
      ),
    );
  }
}
