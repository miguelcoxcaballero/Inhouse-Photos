import 'package:flutter/material.dart';
import 'package:immich_mobile/constants/colors.dart';
import 'package:immich_mobile/theme/theme_data.dart';

// Generating all ten light/dark Material palettes during startup blocks the
// first gallery frame. Build a pair the first time that preset is requested.
final _themePresets = <ImmichColorPreset, ImmichTheme>{};

ImmichTheme _buildTheme(ImmichColorPreset preset) => switch (preset) {
  ImmichColorPreset.indigo => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: immichBrandColorLight).copyWith(
      primary: immichBrandColorLight,
      onSurface: const Color(0xFF1F1F1F),
      onSurfaceVariant: const Color(0xFF444746),
      surface: Colors.white,
      surfaceContainer: const Color(0xFFF0F4F9),
      surfaceContainerLow: const Color(0xFFF8FAFD),
      secondaryContainer: const Color(0xFFC2E7FF),
      onSecondaryContainer: const Color(0xFF001D35),
      primaryContainer: const Color(0xFFD3E3FD),
      onPrimaryContainer: const Color(0xFF041E49),
    ),
    dark: ColorScheme.fromSeed(seedColor: immichBrandColorDark, brightness: Brightness.dark).copyWith(
      primary: immichBrandColorDark,
      surface: const Color(0xFF131314),
      surfaceContainer: const Color(0xFF25272A),
      secondaryContainer: const Color(0xFF084C72),
      onSecondaryContainer: const Color(0xFFC2E7FF),
    ),
  ),
  ImmichColorPreset.deepPurple => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFF6F43C0)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFFD3BBFF), brightness: Brightness.dark),
  ),
  ImmichColorPreset.pink => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFFED79B5)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFFED79B5), brightness: Brightness.dark),
  ),
  ImmichColorPreset.red => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFFC51C16)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFFD3302F), brightness: Brightness.dark),
  ),
  ImmichColorPreset.orange => ImmichTheme(
    light: ColorScheme.fromSeed(
      seedColor: const Color(0xffff5b01),
      dynamicSchemeVariant: DynamicSchemeVariant.fidelity,
    ),
    dark: ColorScheme.fromSeed(
      seedColor: const Color(0xFFCC6D08),
      brightness: Brightness.dark,
      dynamicSchemeVariant: DynamicSchemeVariant.fidelity,
    ),
  ),
  ImmichColorPreset.yellow => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFFFFB400)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFFFFB400), brightness: Brightness.dark),
  ),
  ImmichColorPreset.lime => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFFCDDC39)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFFCDDC39), brightness: Brightness.dark),
  ),
  ImmichColorPreset.green => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFF18C249)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFF18C249), brightness: Brightness.dark),
  ),
  ImmichColorPreset.cyan => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFF00BCD4)),
    dark: ColorScheme.fromSeed(seedColor: const Color(0xFF00BCD4), brightness: Brightness.dark),
  ),
  ImmichColorPreset.slateGray => ImmichTheme(
    light: ColorScheme.fromSeed(seedColor: const Color(0xFF696969), dynamicSchemeVariant: DynamicSchemeVariant.neutral),
    dark: ColorScheme.fromSeed(
      seedColor: const Color(0xff696969),
      brightness: Brightness.dark,
      dynamicSchemeVariant: DynamicSchemeVariant.neutral,
    ),
  ),
};

extension ImmichColorModeExtension on ImmichColorPreset {
  ImmichTheme get themeOfPreset => _themePresets[this] ??= _buildTheme(this);
}
