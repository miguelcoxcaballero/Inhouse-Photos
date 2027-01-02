import 'dart:io';

import 'package:auto_route/auto_route.dart';
import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:flutter_hooks/flutter_hooks.dart' hide Store;
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/data/store.dart';
import 'package:immich_mobile/extensions/build_context_extensions.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/providers/auth.provider.dart';
import 'package:immich_mobile/routing/router.dart';
import 'package:immich_mobile/widgets/settings/advanced_settings.dart';
import 'package:immich_mobile/widgets/settings/app_health_settings.dart';
import 'package:immich_mobile/widgets/settings/asset_list_settings/asset_list_settings.dart';
import 'package:immich_mobile/widgets/settings/asset_viewer_settings/asset_viewer_settings.dart';
import 'package:immich_mobile/widgets/settings/backup_settings/backup_settings.dart';
import 'package:immich_mobile/widgets/settings/beta_sync_settings/sync_status_and_actions.dart';
import 'package:immich_mobile/widgets/settings/free_up_space_settings.dart';
import 'package:immich_mobile/widgets/settings/inhouse_updates_settings.dart';
import 'package:immich_mobile/widgets/settings/language_settings.dart';
import 'package:immich_mobile/widgets/settings/networking_settings/networking_settings.dart';
import 'package:immich_mobile/widgets/settings/notification_setting.dart';
import 'package:immich_mobile/widgets/settings/passkey_settings.dart';
import 'package:immich_mobile/widgets/settings/preference_settings/preference_setting.dart';
import 'package:immich_mobile/widgets/settings/server_management_settings.dart';
import 'package:immich_mobile/widgets/settings/settings_card.dart';

enum SettingSection {
  backup(Icons.cloud_upload_outlined),
  server(Icons.computer_outlined),
  freeUpSpace(Icons.cleaning_services_outlined),
  preferences(Icons.tune_rounded),
  notifications(Icons.notifications_none_rounded),
  updates(Icons.system_update_outlined),
  timeline(Icons.grid_view_rounded),
  assetViewer(Icons.photo_outlined),
  languages(Icons.language_rounded),
  passkeys(Icons.key_outlined),
  networking(Icons.wifi_rounded),
  beta(Icons.sync_rounded),
  health(Icons.monitor_heart_outlined),
  advanced(Icons.settings_outlined);

  const SettingSection(this.icon);
  final IconData icon;

  String label(BuildContext context) {
    final es = Localizations.localeOf(context).languageCode == 'es';
    return switch (this) {
      backup => 'backup'.tr(),
      server => es ? 'Tu ordenador' : 'Your PC',
      freeUpSpace => 'free_up_space'.tr(),
      preferences => 'preferences_settings_title'.tr(),
      notifications => 'notifications'.tr(),
      updates => es ? 'Actualizaciones' : 'Updates',
      timeline => 'asset_list_settings_title'.tr(),
      assetViewer => es ? 'Visor de fotos' : 'asset_viewer_settings_title'.tr(),
      languages => 'language'.tr(),
      passkeys => context.t.passkeys(count: 2),
      networking => 'networking_settings'.tr(),
      beta => 'sync_status'.tr(),
      health => es ? 'Diagnóstico' : 'Diagnostics',
      advanced => es ? 'Opciones avanzadas' : 'advanced'.tr(),
    };
  }

  Widget get widget => switch (this) {
    SettingSection.updates => const InhouseUpdatesSettings(),
    SettingSection.health => const AppHealthSettings(),
    SettingSection.server => const ServerManagementSettings(),
    SettingSection.advanced => const AdvancedSettings(),
    SettingSection.assetViewer => const AssetViewerSettings(),
    SettingSection.backup => const BackupSettings(),
    SettingSection.freeUpSpace => const FreeUpSpaceSettings(),
    SettingSection.languages => const LanguageSettings(),
    SettingSection.networking => const NetworkingSettings(),
    SettingSection.notifications => const NotificationSetting(),
    SettingSection.passkeys => const PasskeySettings(),
    SettingSection.preferences => const PreferenceSetting(),
    SettingSection.timeline => const AssetListSettings(),
    SettingSection.beta => const SyncStatusAndActions(),
  };
}

const _secondary = [
  SettingSection.timeline,
  SettingSection.assetViewer,
  SettingSection.languages,
  SettingSection.networking,
  SettingSection.beta,
  SettingSection.health,
  SettingSection.advanced,
];

List<List<SettingSection>> settingsGroups({required bool admin, required bool android, required bool passkeys}) => [
  [SettingSection.backup, if (admin) SettingSection.server, SettingSection.freeUpSpace],
  [
    SettingSection.preferences,
    SettingSection.notifications,
    if (passkeys) SettingSection.passkeys,
    if (android) SettingSection.updates,
  ],
];

@RoutePage()
class SettingsPage extends ConsumerWidget {
  const SettingsPage({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final admin = ref.watch(authProvider.select((user) => user.isAdmin));
    final passkeys =
        ref.watch(authProvider.select((user) => user.isAuthenticated)) &&
        (ref.watch(Store.passkeys.enabled()).valueOrNull ?? false);
    final groups = settingsGroups(admin: admin, android: Platform.isAndroid, passkeys: passkeys);
    return Scaffold(
      appBar: AppBar(centerTitle: false, title: const Text('settings').tr()),
      body: SafeArea(
        top: false,
        child: MediaQuery.sizeOf(context).width < 700
            ? SettingsOverview(groups: groups)
            : _TabletLayout(groups: groups),
      ),
    );
  }
}

class SettingsOverview extends StatelessWidget {
  const SettingsOverview({super.key, required this.groups});

  final List<List<SettingSection>> groups;

  @override
  Widget build(BuildContext context) {
    final colors = context.colorScheme;
    SettingsCard row(SettingSection item) => SettingsCard(
      title: item.label(context),
      icon: item.icon,
      settingRoute: item == SettingSection.beta ? const SyncStatusRoute() : SettingsSubRoute(section: item),
    );

    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
      children: [
        for (final group in groups) ...[
          SettingsGroup(children: [for (final item in group) row(item)]),
          const SizedBox(height: 12),
        ],
        SettingsGroup(
          children: [
            ExpansionTile(
              key: const PageStorageKey('photos.more_settings'),
              tilePadding: const EdgeInsets.symmetric(horizontal: 20),
              shape: const Border(),
              collapsedShape: const Border(),
              leading: const Icon(Icons.more_horiz_rounded),
              textColor: colors.onSurface,
              collapsedTextColor: colors.onSurface,
              iconColor: colors.primary,
              collapsedIconColor: colors.onSurfaceVariant,
              title: Text(Localizations.localeOf(context).languageCode == 'es' ? 'Más ajustes' : 'More settings'),
              children: [
                for (final item in _secondary) row(item),
                SettingsCard(
                  icon: Icons.auto_awesome_outlined,
                  title: context.t.whats_new,
                  settingRoute: const WhatsNewRoute(),
                ),
              ],
            ),
          ],
        ),
      ],
    );
  }
}

class _TabletLayout extends HookWidget {
  const _TabletLayout({required this.groups});
  final List<List<SettingSection>> groups;

  @override
  Widget build(BuildContext context) {
    final selected = useState(SettingSection.backup);
    return Row(
      children: [
        SizedBox(
          width: (MediaQuery.sizeOf(context).width * 0.35).clamp(245.0, 340.0),
          child: ListView(
            padding: const EdgeInsets.fromLTRB(12, 4, 12, 24),
            children: [
              for (final group in [...groups, _secondary]) ...[
                if (group != groups.first) const Divider(height: 24),
                for (final item in group)
                  ListTile(
                    title: Text(item.label(context)),
                    leading: Icon(item.icon),
                    selected: item == selected.value,
                    shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(24)),
                    selectedColor: context.colorScheme.onSecondaryContainer,
                    selectedTileColor: context.colorScheme.secondaryContainer,
                    onTap: () => selected.value = item,
                  ),
              ],
              ListTile(
                title: Text(context.t.whats_new),
                leading: const Icon(Icons.auto_awesome_outlined),
                onTap: () => context.pushRoute(const WhatsNewRoute()),
              ),
            ],
          ),
        ),
        const VerticalDivider(width: 1),
        Expanded(child: selected.value.widget),
      ],
    );
  }
}

@RoutePage()
class SettingsSubPage extends StatelessWidget {
  const SettingsSubPage(this.section, {super.key});

  final SettingSection section;

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(centerTitle: false, title: Text(section.label(context))),
      body: SafeArea(top: false, child: section.widget),
    );
  }
}
