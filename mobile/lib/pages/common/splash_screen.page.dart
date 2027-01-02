import 'dart:async';

import 'package:auto_route/auto_route.dart';
import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/constants/locales.dart';
import 'package:immich_mobile/data/db/main/database.dart';
import 'package:immich_mobile/domain/models/config/app_config.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/entities/store.entity.dart';
import 'package:immich_mobile/extensions/platform_extensions.dart';
import 'package:immich_mobile/generated/codegen_loader.g.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline_placeholder.dart';
import 'package:immich_mobile/providers/app_life_cycle.provider.dart';
import 'package:immich_mobile/providers/auth.provider.dart';
import 'package:immich_mobile/providers/background_sync.provider.dart';
import 'package:immich_mobile/providers/backup/backup.provider.dart';
import 'package:immich_mobile/providers/server_info.provider.dart';
import 'package:immich_mobile/providers/view_intent/view_intent_handler.provider.dart';
import 'package:immich_mobile/providers/websocket.provider.dart';
import 'package:immich_mobile/routing/router.dart';
import 'package:immich_mobile/services/immich_logger.service.dart';
import 'package:immich_mobile/theme/color_scheme.dart';
import 'package:immich_mobile/theme/theme_data.dart';
import 'package:immich_mobile/utils/fallback_localizations.dart';
import 'package:immich_mobile/widgets/common/immich_logo.dart';
import 'package:immich_mobile/widgets/common/immich_title_text.dart';
import 'package:logging/logging.dart';
import 'package:url_launcher/url_launcher.dart' show LaunchMode, launchUrl;

class BootstrapErrorWidget extends StatelessWidget {
  final String error;
  final String stack;

  const BootstrapErrorWidget({super.key, required this.error, required this.stack});

  @override
  Widget build(BuildContext _) {
    final immichTheme = defaultConfig.theme.primaryColor.themeOfPreset;

    return EasyLocalization(
      supportedLocales: locales.values.toList(),
      path: translationsPath,
      useFallbackTranslations: true,
      fallbackLocale: locales.values.first,
      assetLoader: const CodegenLoader(),
      child: Builder(
        builder: (lCtx) => LaunchHandoff(
          child: MaterialApp(
            builder: LaunchHandoff.localized,
            title: 'Inhouse Photos',
            debugShowCheckedModeBanner: true,
            localizationsDelegates: [...lCtx.localizationDelegates, ...fallbackLocalizationDelegates],
            supportedLocales: lCtx.supportedLocales,
            locale: lCtx.locale,
            themeMode: ThemeMode.system,
            darkTheme: getThemeData(colorScheme: immichTheme.dark, locale: lCtx.locale),
            theme: getThemeData(colorScheme: immichTheme.light, locale: lCtx.locale),
            home: Builder(
              builder: (ctx) => Scaffold(
                body: Column(
                  children: [
                    const SafeArea(
                      bottom: false,
                      child: Padding(
                        padding: EdgeInsets.symmetric(horizontal: 24, vertical: 16),
                        child: Row(
                          mainAxisAlignment: MainAxisAlignment.center,
                          children: [ImmichLogo(size: 48), SizedBox(width: 12), ImmichTitleText(fontSize: 24)],
                        ),
                      ),
                    ),
                    Expanded(
                      child: SingleChildScrollView(
                        padding: const EdgeInsets.all(16),
                        child: _ErrorCard(error: error, stack: stack),
                      ),
                    ),
                    const Divider(height: 1),
                    SafeArea(
                      top: false,
                      child: Padding(
                        padding: const EdgeInsets.fromLTRB(24, 16, 24, 16),
                        child: _BottomPanel(startupError: '$error\n\n$stack'),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class _BottomPanel extends StatefulWidget {
  final String startupError;

  const _BottomPanel({required this.startupError});

  @override
  State<_BottomPanel> createState() => _BottomPanelState();
}

class _BottomPanelState extends State<_BottomPanel> {
  bool _cleared = false;

  Future<void> _clearDatabase() async {
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (dialogCtx) => AlertDialog(
        title: Text(context.t.reset_sqlite_clear_app_data),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(context.t.reset_sqlite_confirmation),
            const SizedBox(height: 12),
            Text(
              context.t.reset_sqlite_confirmation_note,
              style: Theme.of(context).textTheme.bodySmall?.copyWith(fontWeight: FontWeight.w600),
            ),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.of(dialogCtx).pop(false), child: Text(context.t.cancel)),
          TextButton(
            onPressed: () => Navigator.of(dialogCtx).pop(true),
            child: Text(context.t.confirm, style: TextStyle(color: Theme.of(context).colorScheme.error)),
          ),
        ],
      ),
    );

    if (confirmed != true || !mounted) {
      return;
    }

    try {
      await deleteSqliteDatabase(name: 'immich');
    } catch (_) {
      return;
    }

    if (mounted) {
      setState(() => _cleared = true);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      spacing: 8,
      children: [
        Text(
          _cleared ? context.t.reset_sqlite_done : context.t.scaffold_body_error_unrecoverable,
          textAlign: TextAlign.center,
          style: Theme.of(context).textTheme.bodySmall,
        ),
        Wrap(
          alignment: WrapAlignment.center,
          children: [
            _ActionLink(
              icon: Icons.bug_report_outlined,
              label: context.t.profile_drawer_github,
              onTap: () => launchUrl(
                Uri.parse('https://github.com/miguelcoxcaballero/Inhouse-Photos/issues'),
                mode: LaunchMode.externalApplication,
              ),
            ),
            _ActionLink(
              icon: Icons.share_outlined,
              label: context.t.share_logs,
              onTap: () => ImmichLogger.shareLogs(context, startupError: widget.startupError),
            ),
            if (!_cleared)
              _ActionLink(
                icon: Icons.delete_outline,
                label: context.t.reset_sqlite_clear_app_data,
                onTap: _clearDatabase,
              ),
          ],
        ),
      ],
    );
  }
}

class _ActionLink extends StatelessWidget {
  final IconData icon;
  final String label;
  final VoidCallback onTap;

  const _ActionLink({required this.icon, required this.label, required this.onTap});

  @override
  Widget build(BuildContext context) {
    return InkWell(
      onTap: onTap,
      borderRadius: const BorderRadius.all(Radius.circular(8)),
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(icon, size: 24),
            const SizedBox(height: 4),
            Text(label, style: const TextStyle(fontSize: 12)),
          ],
        ),
      ),
    );
  }
}

class _ErrorCard extends StatelessWidget {
  final String error;
  final String stack;

  const _ErrorCard({required this.error, required this.stack});

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final textTheme = Theme.of(context).textTheme;

    return Card(
      clipBehavior: Clip.antiAlias,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          ColoredBox(
            color: scheme.error,
            child: Padding(
              padding: const EdgeInsets.fromLTRB(12, 8, 8, 8),
              child: Row(
                children: [
                  Expanded(
                    child: Text(
                      context.t.scaffold_body_error_occurred,
                      style: textTheme.titleSmall?.copyWith(color: scheme.onError),
                    ),
                  ),
                  IconButton(
                    tooltip: context.t.copy_error,
                    padding: EdgeInsets.zero,
                    constraints: const BoxConstraints(),
                    icon: Icon(Icons.copy_outlined, size: 16, color: scheme.onError),
                    onPressed: () => Clipboard.setData(ClipboardData(text: '$error\n\n$stack')),
                  ),
                ],
              ),
            ),
          ),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Text(error, style: textTheme.bodyMedium),
          ),
          const Divider(height: 1),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(context.t.stacktrace, style: textTheme.labelMedium),
                const SizedBox(height: 4),
                SelectableText(stack, style: textTheme.bodySmall?.copyWith(fontFamily: 'GoogleSansCode')),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

@RoutePage()
class SplashScreenPage extends StatefulHookConsumerWidget {
  const SplashScreenPage({super.key, this.deepLink});

  final PageRouteInfo? deepLink;

  @override
  SplashScreenPageState createState() => SplashScreenPageState();
}

/// A previous user and endpoint let the normal guarded route display its
/// local timeline without waiting for Wi-Fi and optional endpoint discovery.
/// The caller catches connection errors and retains the last working URL.
Future<bool> prepareStoredGallery({
  required bool cached,
  required bool Function() current,
  required VoidCallback show,
  required Future<void> Function() selectEndpoint,
}) async {
  if (!current()) {
    return false;
  }
  if (cached) {
    show();
  }
  await selectEndpoint();
  if (!current()) {
    return false;
  }
  if (!cached) {
    show();
  }
  return true;
}

class SplashScreenPageState extends ConsumerState<SplashScreenPage> {
  final log = Logger("SplashScreenPage");

  @override
  void initState() {
    super.initState();
    // Allow the router to finish mounting before replacing the splash.
    scheduleMicrotask(() {
      if (mounted) {
        unawaited(_resumeSession());
      }
    });
  }

  Future<void> _resumeSession() async {
    final serverUrl = Store.tryGet(StoreKey.serverUrl);
    final accessToken = Store.tryGet(StoreKey.accessToken);
    final auth = ref.read(authProvider.notifier);
    final router = context.router;
    if (accessToken == null || accessToken.isEmpty || serverUrl == null || serverUrl.isEmpty) {
      unawaited(auth.logout());
      unawaited(router.replaceAll([const LoginRoute()]));
      return;
    }

    // Resolve providers before navigating. Network work can complete after
    // this short-lived route has been disposed or a user has signed out.
    final infoProvider = ref.read(serverInfoProvider.notifier);
    final wsProvider = ref.read(websocketProvider.notifier);
    final backgroundManager = ref.read(backgroundSyncProvider);
    final backup = ref.read(backupProvider.notifier);
    final lifeCycle = ref.read(appStateProvider.notifier);
    final viewIntentHandler = ref.read(viewIntentHandlerProvider);
    bool current() =>
        Store.tryGet(StoreKey.accessToken) == accessToken && Store.tryGet(StoreKey.serverUrl) == serverUrl;
    bool hasEndpoint() => Store.tryGet(StoreKey.serverEndpoint)?.isNotEmpty ?? false;

    final ready = await prepareStoredGallery(
      cached: hasEndpoint() && Store.tryGet(StoreKey.currentUser) != null,
      current: current,
      show: () {
        if (mounted && hasEndpoint() && router.current.name == SplashScreenRoute.name) {
          unawaited(router.replace(const TabShellRoute()));
        }
      },
      selectEndpoint: () async {
        try {
          await auth.setOpenApiServiceEndpoint();
        } catch (error, stack) {
          log.warning('Using the last confirmed server', error, stack);
        }
      },
    );
    if (!ready || !current()) {
      return;
    }
    if (!hasEndpoint()) {
      unawaited(auth.logout());
      unawaited(router.replaceAll([const LoginRoute()]));
      return;
    }

    try {
      if (!await auth.saveAuthInfo(accessToken: accessToken) || !current()) {
        return;
      }
    } catch (error, stack) {
      log.severe('Failed to resume the saved session', error, stack);
      if (current()) {
        unawaited(auth.logout());
        unawaited(router.replaceAll([const LoginRoute()]));
      }
      return;
    }
    try {
      wsProvider.connect();
      unawaited(infoProvider.getServerInfo());
      bool syncSuccess = false;
      await Future.wait([
        backgroundManager.syncLocal(full: true),
        backgroundManager.syncRemote().then((success) => syncSuccess = success),
      ]);
      if (!current()) {
        return;
      }
      await viewIntentHandler.flushDeferredViewIntent();
      if (!current()) {
        return;
      }
      if (syncSuccess) {
        unawaited(_resumeBackup(backup, lifeCycle));
      }
      await backgroundManager.hashAssets();
      if (!current()) {
        return;
      }
      if (syncSuccess) {
        unawaited(_resumeBackup(backup, lifeCycle));
      }
      if (SettingsRepository.instance.appConfig.backup.syncAlbums) {
        await backgroundManager.syncLinkedAlbum();
      }
    } catch (error, stack) {
      log.severe('Failed establishing connection to the server', error, stack);
    }
  }

  Future<void> _resumeBackup(BackupNotifier notifier, AppLifeCycleNotifier lifeCycle) async {
    final isEnableBackup = SettingsRepository.instance.appConfig.backup.enabled;

    if (isEnableBackup) {
      final currentUser = Store.tryGet(StoreKey.currentUser);
      if (currentUser != null) {
        // TODO(rewrite): Remove this check and requestFullResume once the splash no longer runs in background launches
        // iOS also runs the splash in background launches, where the app is never resumed.
        // there the foreground backup waits for the first resume instead of uploading off screen
        if (CurrentPlatform.isIOS && WidgetsBinding.instance.lifecycleState != AppLifecycleState.resumed) {
          lifeCycle.requestFullResume();
          return;
        }
        unawaited(notifier.startForegroundBackup(currentUser.id));
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    return const Scaffold(body: TimelinePlaceholder());
  }
}
