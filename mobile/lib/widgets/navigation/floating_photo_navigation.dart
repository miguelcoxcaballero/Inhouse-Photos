import 'dart:math' as math;

import 'package:flutter/material.dart';

const _labelStyle = TextStyle(fontSize: 14, fontWeight: FontWeight.w500);

/// A compact navigation island with Search kept outside the tab capsule.
///
/// The surrounding scaffold extends its body underneath this widget. SafeArea
/// still reserves the system gesture area and the body receives the complete
/// navigation inset, so its last item can scroll clear of the controls.
class FloatingPhotoNavigation extends StatelessWidget {
  const FloatingPhotoNavigation({
    super.key,
    required this.destinations,
    required this.selectedIndex,
    required this.onDestinationSelected,
    required this.searchLabel,
    this.onSearch,
  });

  final List<NavigationDestination> destinations;
  final int selectedIndex;
  final ValueChanged<int> onDestinationSelected;
  final String searchLabel;
  final VoidCallback? onSearch;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    final height = MediaQuery.textScalerOf(context).scale(14) > 20 ? 76.0 : 56.0;
    return SafeArea(
      top: false,
      minimum: const EdgeInsets.fromLTRB(16, 8, 16, 12),
      child: Align(
        heightFactor: 1,
        alignment: Alignment.bottomCenter,
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 560),
          child: Row(
            children: [
              Expanded(
                child: Material(
                  color: colors.surfaceContainer,
                  elevation: 3,
                  shadowColor: colors.shadow.withValues(alpha: 0.25),
                  borderRadius: BorderRadius.circular(height / 2),
                  clipBehavior: Clip.antiAlias,
                  child: SizedBox(
                    height: height,
                    child: Padding(
                      padding: const EdgeInsets.symmetric(horizontal: 6),
                      child: LayoutBuilder(
                        builder: (context, constraints) {
                          // Measure complete translations, not their character
                          // counts. "Crear" fits even on a 360 dp display.
                          final style = DefaultTextStyle.of(context).style.merge(_labelStyle);
                          final painter = TextPainter(
                            textDirection: Directionality.of(context),
                            textScaler: MediaQuery.textScalerOf(context),
                            locale: Localizations.maybeLocaleOf(context),
                            maxLines: 1,
                          );
                          final widths = <double>[];
                          for (final destination in destinations) {
                            painter.text = TextSpan(text: destination.label, style: style);
                            painter.layout();
                            widths.add(painter.width);
                          }
                          final fitsHeight = painter.height <= height - 14;
                          painter.dispose();
                          final full = [
                            for (var i = 0; i < widths.length; i++)
                              math.max(48.0, widths[i] + (i == selectedIndex ? 50 : 16)),
                          ];
                          final short = [for (final width in widths) math.max(48.0, width + 12)];
                          double total(List<double> values) => values.fold(0, (sum, x) => sum + x);
                          final fullLabels = fitsHeight && total(full) <= constraints.maxWidth;
                          final iconsOnly = !fitsHeight || (!fullLabels && total(short) > constraints.maxWidth);
                          final fitted = fullLabels ? full : short;
                          final extra =
                              (constraints.maxWidth - total(fitted)) /
                              math.max(1, fitted.length - (fullLabels ? 1 : 0));

                          return Row(
                            children: [
                              for (var index = 0; index < destinations.length; index++)
                                SizedBox(
                                  width: iconsOnly
                                      ? constraints.maxWidth / destinations.length
                                      : fitted[index] + (fullLabels && index == selectedIndex ? 0 : extra),
                                  child: _Destination(
                                    destination: destinations[index],
                                    selected: index == selectedIndex,
                                    iconsOnly: iconsOnly,
                                    fullLabels: fullLabels,
                                    onTap: () => onDestinationSelected(index),
                                  ),
                                ),
                            ],
                          );
                        },
                      ),
                    ),
                  ),
                ),
              ),
              const SizedBox(width: 8),
              SizedBox.square(
                dimension: height,
                child: IconButton.filledTonal(
                  onPressed: onSearch,
                  tooltip: searchLabel,
                  style: IconButton.styleFrom(
                    backgroundColor: colors.surfaceContainer,
                    foregroundColor: colors.onSurface,
                    shadowColor: colors.shadow.withValues(alpha: 0.25),
                    elevation: 3,
                  ),
                  icon: const Icon(Icons.search_rounded, size: 26),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _Destination extends StatelessWidget {
  const _Destination({
    required this.destination,
    required this.selected,
    required this.iconsOnly,
    required this.fullLabels,
    required this.onTap,
  });

  final NavigationDestination destination;
  final bool selected;
  final bool iconsOnly;
  final bool fullLabels;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    final foreground = !destination.enabled
        ? colors.onSurface.withValues(alpha: 0.38)
        : selected
        ? colors.onSecondaryContainer
        : colors.onSurfaceVariant;
    return Semantics(
      selected: selected,
      button: true,
      enabled: destination.enabled,
      label: destination.label,
      onTap: destination.enabled ? onTap : null,
      excludeSemantics: true,
      child: Tooltip(
        message: destination.label,
        child: Material(
          color: Colors.transparent,
          child: InkWell(
            borderRadius: BorderRadius.circular(28),
            onTap: destination.enabled ? onTap : null,
            // Keep the complete 56dp tab as the touch target; only its painted
            // selected pill is inset to match the compact floating navigation.
            child: Padding(
              padding: const EdgeInsets.symmetric(vertical: 6),
              child: DecoratedBox(
                decoration: BoxDecoration(
                  color: selected ? colors.secondaryContainer : Colors.transparent,
                  borderRadius: BorderRadius.circular(28),
                ),
                child: Padding(
                  padding: EdgeInsets.symmetric(horizontal: fullLabels ? (selected ? 12 : 8) : 6),
                  child: Center(
                    child: Row(
                      mainAxisSize: MainAxisSize.min,
                      mainAxisAlignment: MainAxisAlignment.center,
                      children: [
                        if (iconsOnly || (selected && fullLabels)) ...[
                          IconTheme(
                            data: IconThemeData(size: iconsOnly ? 24 : 20, color: foreground),
                            child: selected ? (destination.selectedIcon ?? destination.icon) : destination.icon,
                          ),
                          if (!iconsOnly) const SizedBox(width: 6),
                        ],
                        if (!iconsOnly)
                          Flexible(
                            child: Text(
                              destination.label,
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              style: _labelStyle.copyWith(color: foreground),
                            ),
                          ),
                      ],
                    ),
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
