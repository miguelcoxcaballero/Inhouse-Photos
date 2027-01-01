import 'package:immich_mobile/launch_probe.dart';
import 'dart:async';
import 'dart:io';
import 'dart:math';

import 'package:auto_route/auto_route.dart';
import 'package:background_downloader/background_downloader.dart';
import 'package:device_info_plus/device_info_plus.dart';
import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_displaymode/flutter_displaymode.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/constants/constants.dart';
import 'package:immich_mobile/constants/locales.dart';
import 'package:immich_mobile/domain/services/background_worker.service.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/entities/store.entity.dart';
import 'package:immich_mobile/extensions/build_context_extensions.dart';
import 'package:immich_mobile/extensions/translate_extensions.dart';
import 'package:immich_mobile/generated/codegen_loader.g.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/infrastructure/repositories/network.repository.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/pages/common/splash_screen.page.dart';
import 'package:immich_mobile/platform/background_worker_lock_api.g.dart';
import 'package:immich_mobile/providers/app_life_cycle.provider.dart';
import 'package:immich_mobile/providers/asset_viewer/share_intent_upload.provider.dart';
import 'package:immich_mobile/providers/view_intent/view_intent_handler.provider.dart';
import 'package:immich_mobile/providers/infrastructure/db.provider.dart';
import 'package:immich_mobile/providers/infrastructure/settings.provider.dart';
import 'package:immich_mobile/providers/infrastructure/timeline_startup.dart';
import 'package:immich_mobile/providers/infrastructure/platform.provider.dart';
import 'package:immich_mobile/providers/locale_provider.dart';
import 'package:immich_mobile/providers/routes.provider.dart';
import 'package:immich_mobile/providers/theme.provider.dart';
import 'package:immich_mobile/routing/app_navigation_observer.dart';
import 'package:immich_mobile/routing/router.dart';
import 'package:immich_mobile/domain/services/local_thumbhash.service.dart';
import 'package:immich_mobile/presentation/widgets/timeline/fixed/segment.model.dart';
import 'package:immich_mobile/presentation/widgets/timeline/timeline_placeholder.dart';
import 'package:immich_mobile/providers/infrastructure/asset.provider.dart';
import 'package:immich_mobile/services/deep_link.service.dart';
import 'package:immich_mobile/services/pairing.service.dart';
import 'package:immich_mobile/theme/dynamic_theme.dart';
import 'package:immich_mobile/theme/theme_data.dart';
import 'package:immich_mobile/utils/bootstrap.dart';
import 'package:immich_mobile/utils/cache/widgets_binding.dart';
import 'package:immich_mobile/utils/cache/custom_image_cache.dart';
import 'package:immich_mobile/utils/debug_print.dart';
import 'package:immich_mobile/utils/licenses.dart';
import 'package:immich_mobile/utils/migration.dart';
import 'package:immich_mobile/widgets/update/required_update_gate.dart';
import 'package:immich_mobile/wm_executor.dart';
import 'package:immich_ui/immich_ui.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:logging/logging.dart';
import 'package:timezone/data/latest.dart';

void main() {
    startupEvent('dart');
  ImmichWidgetsBinding();
    startupEvent('binding');
  unawaited(BackgroundWorkerLockService(BackgroundWorkerLockApi()).lock());
  runApp(const AppStartup(initialize: _startApp));
}

/// Paint before SQLite, migrations and the download manager finish. There is
/// only one boot attempt, even if the OS changes the window size or theme.
class AppStartup extends StatefulWidget {
  const AppStartup({super.key, required this.initialize});
  final Future<Widget> Function() initialize;

  @override
  State<AppStartup> createState() => _AppStartupState();
}

class _AppStartupState extends State<AppStartup> {
  late final Future<Widget> _app;

  @override
  void initState() {
    super.initState();
    _app = Future<Widget>.sync(widget.initialize);
  }

  @override
  Widget build(BuildContext context) => FutureBuilder<Widget>(
    future: _app,
    builder: (context, result) {
      if (result.hasError) {
        return BootstrapErrorWidget(error: result.error.toString(), stack: result.stackTrace.toString());
      }
      return result.data ?? const LaunchPlaceholder();
    },
  );
}

Future<Widget> _startApp() async {
  // Run independent native requests while the library opens. Wait until
  // the first frame is submitted before building the locale and time tables.
  startupEvent('domain');
    final domain = Bootstrap.initDomain();
  await Future.wait<Object?>([
    domain,
    EasyLocalization.ensureInitialized(),
    WidgetsBinding.instance.endOfFrame.then<void>((_) async {
      startupEvent('firstpaint');
    initializeTimeZones();
      startupEvent('zones');
      await Future.wait([initializeDateFormatting().then((_)=>startupEvent('intl')), DynamicTheme.fetchSystemPalette().then((_)=>startupEvent('palette'))]);
    startupEvent('theme');
    }),
    workerManagerPatch.init(dynamicSpawning: true, isolatesCount: max(Platform.numberOfProcessors - 1, 5)),
  ]);
  final (drift, _) = await domain;
    startupEvent('services');
  await initApp();
  await migrateDatabaseIfNeeded(drift);
    startupEvent('migrated');

  return ProviderScope(overrides: [driftProvider.overrideWith(driftOverride(drift))], child: const MainWidget());
}

Future<void> initApp() async {
  applyImageCacheMode(PaintingBinding.instance.imageCache, SettingsRepository.instance.appConfig.image.cacheMode);

  // The display mode does not gate authentication, migration or the first frame.
  if (Platform.isAndroid) {
    unawaited(
      FlutterDisplayMode.setHighRefreshRate().catchError((Object error) {
        dPrint(() => "Error setting high refresh rate: $error");
      }),
    );
  }

  final log = Logger("ImmichErrorLogger");

  FlutterError.onError = (details) {
    FlutterError.presentError(details);
    log.severe(
      'FlutterError - Catch all',
      "${details.toString()}\nException: ${details.exception}\nLibrary: ${details.library}\nContext: ${details.context}",
      details.stack,
    );
  };

  PlatformDispatcher.instance.onError = (error, stack) {
    log.severe('PlatformDispatcher - Catch all', error, stack);
    return true;
  };

  startupEvent('download');
    await _configureDownloads();
    startupEvent('downloaded');

  LicenseRegistry.addLicense(() async* {
    for (final license in nonPubLicenses.entries) {
      yield LicenseEntryWithLineBreaks([license.key], license.value);
    }
  });
}

Future<void> _configureDownloads() async {
  // Initialize the file downloader.
  final backupSpeed = SettingsRepository.instance.appConfig.backup.speed;
  final holdingQueue = switch (backupSpeed) {
    .balanced => (4, 4, 3),
    .fast => (6, 6, 4),
    .maximum => (8, 8, 6),
  };
  await FileDownloader().configure(
    globalConfig: [(Config.holdingQueue, holdingQueue), (Config.runInForegroundIfFileLargerThan, 256)],
  );

  startupEvent('livegroup');
    await FileDownloader().trackTasksInGroup(kDownloadGroupLivePhoto, markDownloadedComplete: false);

  unawaited(FileDownloader().trackTasks());
}

class ImmichApp extends ConsumerStatefulWidget {
  const ImmichApp({super.key});

  @override
  ImmichAppState createState() => ImmichAppState();
}

class ImmichAppState extends ConsumerState<ImmichApp> with WidgetsBindingObserver {
  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    switch (state) {
      case AppLifecycleState.resumed:
        dPrint(() => "[APP STATE] resumed");
        ref.read(appStateProvider.notifier).handleAppResume();
        unawaited(ref.read(viewIntentHandlerProvider).onAppResumed());
        unawaited(ref.read(localThumbHashServiceProvider).start());
        break;
      case AppLifecycleState.inactive:
        dPrint(() => "[APP STATE] inactive");
        ref.read(appStateProvider.notifier).handleAppInactivity();
        break;
      case AppLifecycleState.paused:
        dPrint(() => "[APP STATE] paused");
        ref.read(appStateProvider.notifier).handleAppPause();
        ref.read(localThumbHashServiceProvider).stop();
        break;
      case AppLifecycleState.detached:
        dPrint(() => "[APP STATE] detached");
        ref.read(appStateProvider.notifier).handleAppDetached();
        ref.read(localThumbHashServiceProvider).stop();
        break;
      case AppLifecycleState.hidden:
        dPrint(() => "[APP STATE] hidden");
        ref.read(appStateProvider.notifier).handleAppHidden();
        break;
    }
  }

  Future<void> initApp() async {
    WidgetsBinding.instance.addObserver(this);

    // Draw the app from edge to edge
    unawaited(SystemChrome.setEnabledSystemUIMode(SystemUiMode.edgeToEdge));

    // Sets the navigation bar color
    SystemUiOverlayStyle overlayStyle = const SystemUiOverlayStyle(systemNavigationBarColor: Colors.transparent);
    if (Platform.isAndroid) {
      // Android 8 does not support transparent app bars
      final info = await DeviceInfoPlugin().androidInfo;
      if (info.version.sdkInt <= 26) {
        overlayStyle = context.isDarkTheme ? SystemUiOverlayStyle.dark : SystemUiOverlayStyle.light;
      }
    }
    SystemChrome.setSystemUIOverlayStyle(overlayStyle);

    await FlutterLocalNotificationsPlugin().initialize(
      const InitializationSettings(
        android: AndroidInitializationSettings('@drawable/notification_icon'),
        iOS: DarwinInitializationSettings(),
      ),
    );

    // Photos waiting to be backed up have no preview from a server, so one is
    // generated here. It stands aside whenever the grid is fetching thumbnails
    // somebody is looking at, and stops while the app is not in front.
    LocalThumbHashService.foregroundIsBusy = denseGridIsResolvingThumbnails;
    unawaited(ref.read(localThumbHashServiceProvider).start());
  }

  Future<DeepLink> _deepLinkBuilder(PlatformDeepLink deepLink) async {
    final currentRouteName = ref.read(currentRouteNameProvider.notifier).state;
    final isColdStart = currentRouteName == null || currentRouteName == SplashScreenRoute.name;

    final pairingInvite = PairingInvite.parse(deepLink.uri.toString());
    if (pairingInvite != null) {
      if (Store.tryGet(StoreKey.accessToken) != null) {
        scaffoldMessengerKey.currentState?.showSnackBar(
          const SnackBar(content: Text('Sign out before connecting this phone to another account.')),
        );
        return DeepLink.none;
      }
      ref.read(pendingPairingInviteProvider.notifier).state = pairingInvite;
      if (currentRouteName == LoginRoute.name) {
        return DeepLink.none;
      }
      if (!isColdStart) {
        unawaited(ref.read(appRouterProvider).push(const LoginRoute()));
        return DeepLink.none;
      }
      return const DeepLink([LoginRoute()]);
    }

    final deepLinkHandler = ref.read(deepLinkServiceProvider);

    PageRouteInfo? route;
    if (deepLink.uri.scheme == "immich") {
      route = await deepLinkHandler.handleScheme(deepLink, ref);
    } else if (deepLink.uri.host == "my.immich.app") {
      route = await deepLinkHandler.handleMyImmichApp(deepLink, ref);
    } else {
      return DeepLink.path(deepLink.path);
    }

    if (route == null) {
      return isColdStart ? DeepLink.defaultPath : DeepLink.none;
    }

    // We need to replace the route if the destination is the current route
    if (!isColdStart) {
      unawaited(
        ref.read(appRouterProvider).pushAndPopUntil(route, predicate: (r) => r.settings.name != route!.routeName),
      );
      return DeepLink.none;
    }

    return DeepLink([
      // we need something to segue back to if the app was cold started
      if (isColdStart) const TabShellRoute(children: [MainTimelineRoute()]),
      route,
    ]);
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    Intl.defaultLocale = context.locale.toLanguageTag();
    WidgetsBinding.instance.addPostFrameCallback((_) {
      configureFileDownloaderNotifications();
    });
  }

  @override
  initState() {
    super.initState();
    startupEvent('mainwidget');
    initApp().then((_) => dPrint(() => "App Init Completed"));
    if (const bool.fromEnvironment('PREPARE_GALLERY')) unawaited(warmStoredTimeline(ref));
    WidgetsBinding.instance.addPostFrameCallback((_) {
      // needs to be delayed so that EasyLocalization is working
      ref.read(backgroundWorkerFgServiceProvider).enable();
      if (Platform.isAndroid) {
        ref
            .read(backgroundWorkerFgServiceProvider)
            .saveNotificationMessage(
              StaticTranslations.instance.uploading_media,
              StaticTranslations.instance.backup_background_service_default_notification,
            );
      }
    });

    ref.read(viewIntentHandlerProvider).init();
    ref.read(shareIntentUploadProvider.notifier).init();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  void reassemble() {
    if (kDebugMode) {
      NetworkRepository.init();
    }
    super.reassemble();
  }

  @override
  Widget build(BuildContext context) {
    startupEvent('startpreset');
    final router = ref.watch(appRouterProvider);
    final immichTheme = ref.watch(immichThemeProvider);
    startupEvent('preset');

    return ProviderScope(
      overrides: [localeProvider.overrideWithValue(context.locale)],
      child: LaunchHandoff(
        child: MaterialApp.router(
          title: 'Inhouse Photos',
          debugShowCheckedModeBanner: true,
          scaffoldMessengerKey: scaffoldMessengerKey,
          localizationsDelegates: context.localizationDelegates,
          supportedLocales: context.supportedLocales,
          locale: context.locale,
          themeMode: ref.watch(appConfigProvider.select((config) => config.theme.mode)),
          darkTheme: getThemeData(colorScheme: immichTheme.dark, locale: context.locale),
          theme: getThemeData(colorScheme: immichTheme.light, locale: context.locale),
          builder: (context, child) => LaunchHandoff.localized(
            context,
            ImmichTranslationProvider(
              translations: ImmichTranslations(
                submit: "submit".t(context: context),
                password: "password".t(context: context),
              ),
              child: ImmichThemeProvider(
                colorScheme: context.colorScheme,
                // Android uses the canonical Inhouse services updater host (optional A/B).
                // Edit inhouse-services-updater first and sync all apps; B needs explicit user request.
                child: Platform.isAndroid ? child! : RequiredUpdateGate(child: child!),
              ),
            ),
          ),
          routerConfig: photoRouterConfig(
            router,
            deepLinkBuilder: _deepLinkBuilder,
            navigatorObservers: () => [AppNavigationObserver(ref: ref)],
          ),
        ),
      ),
    );
  }
}

/// Keep the same private first frame while the initial deep link resolves.
/// AutoRoute otherwise fills the window with the theme's empty surface.
RouterConfig<UrlState> photoRouterConfig(
  RootStackRouter router, {
  required DeepLinkBuilder deepLinkBuilder,
  required NavigatorObserversBuilder navigatorObservers,
}) => router.config(
  placeholder: (_) => const LaunchPlaceholder(),
  deepLinkBuilder: deepLinkBuilder,
  navigatorObservers: navigatorObservers,
);

class MainWidget extends StatelessWidget {
  const MainWidget({super.key});

  @override
  Widget build(BuildContext context) {
    startupEvent('localize');
    return EasyLocalization(
      supportedLocales: locales.values.toList(),
      path: translationsPath,
      useFallbackTranslations: true,
      fallbackLocale: locales.values.first,
      assetLoader: const CodegenLoader(),
      child: const ImmichApp(),
    );
  }
}
