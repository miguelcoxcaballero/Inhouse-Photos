import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:immich_mobile/extensions/build_context_extensions.dart';

class SettingsCard extends StatelessWidget {
  const SettingsCard({super.key, required this.icon, required this.title, required this.settingRoute});

  final IconData icon;
  final String title;
  final PageRouteInfo settingRoute;

  @override
  Widget build(BuildContext context) {
    final narrow = MediaQuery.sizeOf(context).width / MediaQuery.textScalerOf(context).scale(18) < 14;
    return ListTile(
      contentPadding: EdgeInsets.symmetric(horizontal: narrow ? 12 : 20, vertical: 3),
      minLeadingWidth: 24,
      horizontalTitleGap: narrow ? 10 : 16,
      leading: Icon(icon, color: context.colorScheme.onSurfaceVariant),
      title: Text(title, style: context.textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w500)),
      trailing: narrow
          ? null
          : Icon(Icons.chevron_right_rounded, color: context.colorScheme.onSurfaceVariant, size: 20),
      onTap: () => context.pushRoute(settingRoute),
    );
  }
}

/// A single rounded surface keeps related settings together while every row
/// retains its own tap target and accessibility label.
class SettingsGroup extends StatelessWidget {
  const SettingsGroup({super.key, required this.children});

  final List<Widget> children;

  @override
  Widget build(BuildContext context) => Material(
    color: context.colorScheme.surfaceContainerLow,
    borderRadius: BorderRadius.circular(24),
    clipBehavior: Clip.antiAlias,
    child: Column(mainAxisSize: MainAxisSize.min, children: children),
  );
}
