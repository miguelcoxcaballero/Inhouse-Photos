import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';

import 'package:auto_route/auto_route.dart';
import 'package:crypto/crypto.dart';
import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_hooks/flutter_hooks.dart' hide Store;
import 'package:fluttertoast/fluttertoast.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/data/store/passkey.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/entities/store.entity.dart';
import 'package:immich_mobile/extensions/build_context_extensions.dart';
import 'package:immich_mobile/extensions/translate_extensions.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/infrastructure/repositories/settings.repository.dart';
import 'package:immich_mobile/models/auth/login_response.model.dart';
import 'package:immich_mobile/providers/auth.provider.dart';
import 'package:immich_mobile/providers/background_sync.provider.dart';
import 'package:immich_mobile/providers/feature_message.provider.dart';
import 'package:immich_mobile/providers/gallery_permission.provider.dart';
import 'package:immich_mobile/providers/oauth.provider.dart';
import 'package:immich_mobile/providers/server_info.provider.dart';
import 'package:immich_mobile/providers/view_intent/view_intent_handler.provider.dart';
import 'package:immich_mobile/providers/websocket.provider.dart';
import 'package:immich_mobile/repositories/permission.repository.dart';
import 'package:immich_mobile/routing/router.dart';
import 'package:immich_mobile/services/pairing.service.dart';
import 'package:immich_mobile/utils/error_handler.dart';
import 'package:immich_mobile/utils/provider_utils.dart';
import 'package:immich_mobile/utils/semver.dart';
import 'package:immich_mobile/utils/url_helper.dart';
import 'package:immich_mobile/utils/version_compatibility.dart';
import 'package:immich_mobile/widgets/common/immich_logo.dart';
import 'package:immich_mobile/widgets/common/immich_title_text.dart';
import 'package:immich_mobile/widgets/common/immich_toast.dart';
import 'package:immich_mobile/widgets/forms/login/pairing_login.dart';
import 'package:immich_ui/immich_ui.dart';
import 'package:logging/logging.dart';
import 'package:openapi/api.dart';
import 'package:package_info_plus/package_info_plus.dart';

class LoginForm extends HookConsumerWidget {
  LoginForm({super.key});

  final log = Logger('LoginForm');

  String? _validateUrl(String? url) => normalizeAndValidateServerUrl(url) ? null : 'login_form_err_invalid_url'.tr();

  String? _validateEmail(String? email) {
    if (email == null || email == '') {
      return null;
    }
    if (email.endsWith(' ')) {
      return 'login_form_err_trailing_whitespace'.tr();
    }
    if (email.startsWith(' ')) {
      return 'login_form_err_leading_whitespace'.tr();
    }
    if (email.contains(' ') || !email.contains('@')) {
      return 'login_form_err_invalid_email'.tr();
    }
    return null;
  }

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final emailController = useTextEditingController.fromValue(TextEditingValue.empty);
    final passwordController = useTextEditingController.fromValue(TextEditingValue.empty);
    final serverEndpointController = useTextEditingController.fromValue(TextEditingValue.empty);
    final passwordFocusNode = useFocusNode();
    final isOauthEnable = useState<bool>(false);
    final isPasswordLoginEnable = useState<bool>(false);
    final isPasskeyEnable = useState<bool>(false);
    final oAuthButtonLabel = useState<String>('OAuth');
    final serverInfo = ref.watch(serverInfoProvider);
    final warningMessage = useState<String?>(null);
    final loginFormKey = GlobalKey<FormState>();
    final ValueNotifier<String?> serverEndpoint = useState<String?>(null);
    final manualMode = useState(false);

    ref.listen<PairingInvite?>(pendingPairingInviteProvider, (_, invite) {
      if (invite != null) {
        serverEndpoint.value = null;
        manualMode.value = false;
      }
    });

    Future<void> checkVersionMismatch() async {
      try {
        final packageInfo = await PackageInfo.fromPlatform();
        if (!context.mounted) {
          return;
        }
        final appSemVer = SemVer.fromString(packageInfo.version);
        final serverSemVer = serverInfo.serverVersion;
        warningMessage.value = getVersionCompatibilityMessage(serverVersion: serverSemVer, appVersion: appSemVer);
      } catch (error) {
        if (!context.mounted) {
          return;
        }
        warningMessage.value = 'Error checking version compatibility';
      }
    }

    useEffect(() {
      unawaited(checkVersionMismatch());
      return null;
    }, [serverInfo.serverVersion]);

    /// Fetch the server login credential and enables oAuth login if necessary
    /// Returns true if successful, false otherwise
    Future<void> getServerAuthSettings() async {
      final sanitizeServerUrl = normalizeServerUrl(serverEndpointController.text);
      final serverUrl = punycodeEncodeUrl(sanitizeServerUrl);

      // Guard empty URL
      if (serverUrl.isEmpty) {
        ImmichToast.show(context: context, msg: "login_form_server_empty".tr(), toastType: ToastType.error);
        return;
      }

      try {
        final endpoint = await ref.read(authProvider.notifier).validateServerUrl(serverUrl);

        if (!context.mounted) {
          return;
        }
        // Fetch and load server config and features
        await ref.read(serverInfoProvider.notifier).getServerInfo();

        if (!context.mounted) {
          return;
        }
        final serverInfo = ref.read(serverInfoProvider);
        final passkeyEnabled = await ref.read(PasskeyStore.instance.enabled().future);
        if (!context.mounted) {
          return;
        }

        final features = serverInfo.serverFeatures;
        final config = serverInfo.serverConfig;

        isOauthEnable.value = features.oauthEnabled;
        isPasswordLoginEnable.value = features.passwordLogin;
        isPasskeyEnable.value = passkeyEnabled;
        oAuthButtonLabel.value = config.oauthButtonText.isNotEmpty ? config.oauthButtonText : 'OAuth';

        serverEndpoint.value = endpoint;
      } on ApiException catch (e) {
        if (!context.mounted) {
          return;
        }
        ImmichToast.show(
          context: context,
          msg: e.message ?? 'login_form_api_exception'.tr(),
          toastType: ToastType.error,
          gravity: ToastGravity.TOP,
        );
        isOauthEnable.value = false;
        isPasswordLoginEnable.value = true;
      } on HandshakeException {
        if (!context.mounted) {
          return;
        }
        ImmichToast.show(
          context: context,
          msg: 'login_form_handshake_exception'.tr(),
          toastType: ToastType.error,
          gravity: ToastGravity.TOP,
        );
        isOauthEnable.value = false;
        isPasswordLoginEnable.value = true;
      } catch (e) {
        if (!context.mounted) {
          return;
        }
        ImmichToast.show(
          context: context,
          msg: 'login_form_server_error'.tr(),
          toastType: ToastType.error,
          gravity: ToastGravity.TOP,
        );
        isOauthEnable.value = false;
        isPasswordLoginEnable.value = true;
      }
    }

    useEffect(() {
      final serverUrl = getServerUrl();
      if (serverUrl != null) {
        serverEndpointController.text = serverUrl;
      }
      return null;
    }, []);

    Future<void> handleSyncFlow() async {
      final backgroundManager = ref.read(backgroundSyncProvider);
      final viewIntentHandler = ref.read(viewIntentHandlerProvider);

      await backgroundManager.syncLocal(full: true);
      await backgroundManager.syncRemote();
      await viewIntentHandler.flushDeferredViewIntent();
      await backgroundManager.hashAssets();

      if (SettingsRepository.instance.appConfig.backup.syncAlbums) {
        await backgroundManager.syncLinkedAlbum();
      }
    }

    Future<void> getManageMediaPermission() async {
      final hasPermission = await ref.read(permissionRepositoryProvider).hasManageMediaPermission();
      if (!context.mounted) {
        return;
      }
      if (!hasPermission) {
        await showDialog(
          context: context,
          builder: (BuildContext context) {
            return AlertDialog(
              shape: const RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(10))),
              elevation: 5,
              title: Text(
                'manage_media_access_title',
                style: TextStyle(fontSize: 16, fontWeight: FontWeight.bold, color: context.primaryColor),
              ).tr(),
              content: SingleChildScrollView(
                child: ListBody(
                  children: [
                    const Text('manage_media_access_subtitle', style: TextStyle(fontSize: 14)).tr(),
                    const SizedBox(height: 4),
                    const Text('manage_media_access_rationale', style: TextStyle(fontSize: 12)).tr(),
                  ],
                ),
              ),
              actions: [
                TextButton(
                  onPressed: () => Navigator.of(context).pop(),
                  child: Text(
                    'cancel'.tr(),
                    style: TextStyle(fontWeight: FontWeight.w600, color: context.primaryColor),
                  ),
                ),
                TextButton(
                  onPressed: () {
                    unawaited(ref.read(permissionRepositoryProvider).requestManageMediaPermission());
                    Navigator.of(context).pop();
                  },
                  child: Text(
                    'manage_media_access_settings'.tr(),
                    style: TextStyle(fontWeight: FontWeight.w600, color: context.primaryColor),
                  ),
                ),
              ],
            );
          },
        );
      }
    }

    bool isSyncRemoteDeletionsMode() => Platform.isAndroid && Store.get(StoreKey.manageLocalMediaAndroid, false);

    Future<void> finishLogin() async {
      await ref.read(galleryPermissionNotifier.notifier).requestGalleryPermission();
      if (isSyncRemoteDeletionsMode()) {
        await getManageMediaPermission();
      }
      unawaited(handleSyncFlow());
      if (!context.mounted) {
        return;
      }

      ref.read(websocketProvider.notifier).connect();
      unawaited(ref.read(featureMessageServiceProvider).markSeen());
      unawaited(context.router.replaceAll([const TabShellRoute()]));
    }

    Future<void> onLogin(LoginResponse result) async {
      if (result.shouldChangePassword && !result.isAdmin && isPasswordLoginEnable.value) {
        unawaited(context.pushRoute(const ChangePasswordRoute()));
        passwordController.clear();
        return;
      }

      await finishLogin();
    }

    Future<void> login() async {
      TextInput.finishAutofillContext();

      // Invalidate all api repository provider instance to take into account new access token
      invalidateAllApiRepositoryProviders(ref);

      try {
        final result = await ref.read(authProvider.notifier).login(emailController.text, passwordController.text);

        if (!context.mounted) {
          return;
        }
        if (result.shouldChangePassword && !result.isAdmin) {
          unawaited(context.pushRoute(const ChangePasswordRoute()));
        } else {
          await ref.read(galleryPermissionNotifier.notifier).requestGalleryPermission();
          if (!context.mounted) {
            return;
          }
          if (isSyncRemoteDeletionsMode()) {
            await getManageMediaPermission();
          }
          if (!context.mounted) {
            return;
          }
          unawaited(handleSyncFlow());
          ref.read(websocketProvider.notifier).connect();
          unawaited(ref.read(featureMessageServiceProvider).markSeen());
          unawaited(context.router.replaceAll([const TabShellRoute()]));
          return;
        }
      } catch (error) {
        if (!context.mounted) {
          return;
        }
        ImmichToast.show(
          context: context,
          msg: "login_form_failed_login".tr(),
          toastType: ToastType.error,
          gravity: ToastGravity.TOP,
        );
      }
    }

    Future<void> finishPairingLogin(String accessToken, Uri origin) async {
      // Establish the public server endpoint before installing the freshly
      // redeemed token in the same auth state used by password/OAuth sign-in.
      await ref.read(authProvider.notifier).validateServerUrl(origin.toString());
      if (!context.mounted) {
        return;
      }
      invalidateAllApiRepositoryProviders(ref);
      late bool isSuccess;
      final auth = ref.read(authProvider.notifier);
      try {
        isSuccess = await auth.saveAuthInfo(accessToken: accessToken);
      } catch (_) {
        await auth.logout();
        rethrow;
      }
      if (!isSuccess) {
        await auth.logout();
        throw StateError('Pairing sign-in could not load the account.');
      }
      if (!context.mounted) {
        return;
      }
      await ref.read(galleryPermissionNotifier.notifier).requestGalleryPermission();
      if (!context.mounted) {
        return;
      }
      if (isSyncRemoteDeletionsMode()) {
        await getManageMediaPermission();
      }
      if (!context.mounted) {
        return;
      }
      unawaited(handleSyncFlow());
      ref.read(websocketProvider.notifier).connect();
      unawaited(ref.read(featureMessageServiceProvider).markSeen());
      unawaited(context.router.replaceAll([const TabShellRoute()]));
    }

    String generateRandomString(int length) {
      const chars = 'AaBbCcDdEeFfGgHhIiJjKkLlMmNnOoPpQqRrSsTtUuVvWwXxYyZz1234567890';
      final random = Random.secure();
      return String.fromCharCodes(Iterable.generate(length, (_) => chars.codeUnitAt(random.nextInt(chars.length))));
    }

    List<int> randomBytes(int length) {
      final random = Random.secure();
      return List<int>.generate(length, (i) => random.nextInt(256));
    }

    /// Per specification, the code verifier must be 43-128 characters long
    /// and consist of characters [A-Z, a-z, 0-9, "-", ".", "_", "~"]
    /// https://datatracker.ietf.org/doc/html/rfc7636#section-4.1
    String randomCodeVerifier() {
      return base64Url.encode(randomBytes(42));
    }

    Future<String> generatePKCECodeChallenge(String codeVerifier) async {
      final bytes = utf8.encode(codeVerifier);
      final digest = sha256.convert(bytes);
      return base64Url.encode(digest.bytes).replaceAll('=', '');
    }

    Future<void> oAuthLogin() async {
      final oAuthService = ref.watch(oAuthServiceProvider);
      String? oAuthServerUrl;

      final state = generateRandomString(32);

      final codeVerifier = randomCodeVerifier();
      final codeChallenge = await generatePKCECodeChallenge(codeVerifier);

      if (!context.mounted) {
        return;
      }
      try {
        oAuthServerUrl = await oAuthService.getOAuthServerUrl(
          normalizeServerUrl(serverEndpointController.text),
          state,
          codeChallenge,
        );

        if (!context.mounted) {
          return;
        }
        // Invalidate all api repository provider instance to take into account new access token
        invalidateAllApiRepositoryProviders(ref);
      } catch (error, stack) {
        log.severe('Error getting OAuth server Url: $error', stack);

        if (!context.mounted) {
          return;
        }
        ImmichToast.show(
          context: context,
          msg: "login_form_failed_get_oauth_server_config".tr(),
          toastType: ToastType.error,
          gravity: ToastGravity.TOP,
        );
        return;
      }

      if (oAuthServerUrl != null) {
        try {
          final loginResponseDto = await oAuthService.oAuthLogin(oAuthServerUrl, state, codeVerifier);

          if (loginResponseDto == null || !context.mounted) {
            return;
          }

          if (!context.mounted) {
            return;
          }
          log.info("Finished OAuth login");

          final isSuccess = await ref
              .watch(authProvider.notifier)
              .saveAuthInfo(accessToken: loginResponseDto.accessToken);

          if (!context.mounted) {
            return;
          }
          if (isSuccess) {
            await ref.read(galleryPermissionNotifier.notifier).requestGalleryPermission();
            if (!context.mounted) {
              return;
            }
            if (isSyncRemoteDeletionsMode()) {
              await getManageMediaPermission();
            }
            if (!context.mounted) {
              return;
            }
            unawaited(handleSyncFlow());
            unawaited(ref.read(featureMessageServiceProvider).markSeen());
            unawaited(context.router.replaceAll([const TabShellRoute()]));
            return;
          }
        } catch (error, stack) {
          log.severe('Error logging in with OAuth: $error', stack);

          if (!context.mounted) {
            return;
          }
          ImmichToast.show(
            context: context,
            msg: error.toString(),
            toastType: ToastType.error,
            gravity: ToastGravity.TOP,
          );
        }
      } else {
        if (!context.mounted) {
          return;
        }
        ImmichToast.show(
          context: context,
          msg: "login_form_failed_get_oauth_server_disable".tr(),
          toastType: ToastType.info,
          gravity: ToastGravity.TOP,
        );
        return;
      }
    }

    Future<void> passkeyLogin() async {
      invalidateAllApiRepositoryProviders(ref);

      try {
        final result = await ref.read(authProvider.notifier).passkeyLogin();
        if (result != null && context.mounted) {
          await onLogin(result);
        }
      } catch (error, stack) {
        log.severe('Error logging in with passkey', error, stack);

        if (!context.mounted) {
          return;
        }

        ImmichToast.show(
          context: context,
          msg: serverErrorMessage(error) ?? context.t.errors.something_went_wrong,
          toastType: ToastType.error,
          gravity: ToastGravity.TOP,
        );
      }
    }

    SingleChildRenderObjectWidget buildVersionCompatWarning() {
      if (warningMessage.value == null) {
        return const SizedBox.shrink();
      }

      return Padding(
        padding: const EdgeInsets.only(bottom: 8.0),
        child: Container(
          padding: const EdgeInsets.all(16),
          decoration: BoxDecoration(
            color: context.isDarkTheme ? Colors.amber.shade700 : Colors.amber.shade100,
            borderRadius: const BorderRadius.all(Radius.circular(12)),
            border: Border.all(color: context.isDarkTheme ? Colors.amber.shade800 : Colors.amber[200]!, width: 2),
          ),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Icon(Icons.warning_amber_rounded, color: Colors.amber.shade800),
              const SizedBox(width: 8),
              Expanded(
                child: Padding(padding: const EdgeInsets.only(top: 2), child: Text(warningMessage.value!)),
              ),
            ],
          ),
        ),
      );
    }

    final serverSelectionOrLogin = serverEndpoint.value == null
        ? (manualMode.value
              ? Padding(
                  padding: const EdgeInsets.only(top: ImmichSpacing.md),
                  child: Column(
                    mainAxisSize: MainAxisSize.max,
                    children: [
                      ImmichForm(
                        onSubmit: getServerAuthSettings,
                        submitText: 'next'.t(context: context),
                        submitIcon: Icons.arrow_forward_rounded,
                        builder: (_, form) => ImmichURLInput(
                          controller: serverEndpointController,
                          label: 'login_form_endpoint_url'.t(context: context),
                          hintText: 'login_form_endpoint_hint'.t(context: context),
                          validator: _validateUrl,
                          keyboardAction: .next,
                          onSubmit: (_) => form.submit(),
                        ),
                      ),
                      ImmichTextButton(
                        labelText: 'settings'.t(context: context),
                        icon: Icons.settings,
                        variant: ImmichVariant.ghost,
                        onPressed: () => context.pushRoute(const SettingsRoute()),
                      ),
                      ImmichTextButton(
                        labelText: 'inhouse_pair_scan'.tr(context: context),
                        icon: Icons.qr_code_scanner,
                        variant: ImmichVariant.ghost,
                        onPressed: () => manualMode.value = false,
                      ),
                    ],
                  ),
                )
              : PairingLogin(onManual: () => manualMode.value = true, onRedeemed: finishPairingLogin))
        : AutofillGroup(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              mainAxisSize: MainAxisSize.max,
              children: [
                buildVersionCompatWarning(),
                Padding(
                  padding: const EdgeInsets.only(bottom: ImmichSpacing.md),
                  child: Text(
                    normalizeServerUrl(serverEndpointController.text),
                    style: context.textTheme.displaySmall,
                    textAlign: TextAlign.center,
                  ),
                ),
                if (isPasswordLoginEnable.value)
                  ImmichForm(
                    onSubmit: login,
                    submitText: 'login'.t(context: context),
                    submitIcon: Icons.login_rounded,
                    builder: (context, form) => Column(
                      spacing: ImmichSpacing.md,
                      children: [
                        ImmichTextInput(
                          controller: emailController,
                          label: 'email'.t(context: context),
                          hintText: 'login_form_email_hint'.t(context: context),
                          validator: _validateEmail,
                          keyboardAction: TextInputAction.next,
                          keyboardType: TextInputType.emailAddress,
                          autofillHints: const [AutofillHints.email],
                          onSubmit: (_) => passwordFocusNode.requestFocus(),
                        ),
                        ImmichPasswordInput(
                          controller: passwordController,
                          focusNode: passwordFocusNode,
                          label: 'password'.t(context: context),
                          hintText: 'login_form_password_hint'.t(context: context),
                          keyboardAction: TextInputAction.go,
                          onSubmit: (_) => form.submit(),
                        ),
                      ],
                    ),
                  ),
                if (isOauthEnable.value)
                  ImmichForm(
                    onSubmit: oAuthLogin,
                    submitText: oAuthButtonLabel.value,
                    submitIcon: Icons.pin_outlined,
                    builder: (context, _) => isPasswordLoginEnable.value
                        ? Padding(
                            padding: const EdgeInsets.only(left: 18.0, right: 18.0, top: 12.0),
                            child: Divider(color: context.isDarkTheme ? Colors.white : Colors.black, height: 5),
                          )
                        : const SizedBox.shrink(),
                  ),
                if (isPasskeyEnable.value)
                  ImmichForm(
                    onSubmit: passkeyLogin,
                    submitText: context.t.login_with_passkey,
                    submitIcon: Icons.key_outlined,
                    builder: (context, _) => isPasswordLoginEnable.value || isOauthEnable.value
                        ? Padding(
                            padding: const EdgeInsets.only(left: 18.0, right: 18.0, top: 12.0),
                            child: Divider(color: context.colorScheme.onSurface, height: 5),
                          )
                        : const SizedBox.shrink(),
                  ),
                if (!isOauthEnable.value && !isPasswordLoginEnable.value && !isPasskeyEnable.value)
                  Center(child: Text(context.t.login_disabled)),
                ImmichTextButton(
                  labelText: 'back'.t(context: context),
                  icon: Icons.arrow_back,
                  variant: ImmichVariant.ghost,
                  onPressed: () => serverEndpoint.value = null,
                ),
              ],
            ),
          );

    return LayoutBuilder(
      builder: (context, constraints) {
        // Center the short scan flow. When the keyboard opens, a larger
        // form scrolls naturally with its focused field still in reach.
        return SingleChildScrollView(
          child: ConstrainedBox(
            constraints: BoxConstraints(minHeight: constraints.maxHeight),
            child: Center(
              child: Container(
                constraints: const BoxConstraints(maxWidth: 376),
                padding: const EdgeInsets.fromLTRB(28, 24, 28, 48),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    const ExcludeSemantics(child: ImmichLogo(size: 82)),
                    const SizedBox(height: 10),
                    const FittedBox(fit: BoxFit.scaleDown, child: ImmichTitleText(fontSize: 32)),
                    const SizedBox(height: 24),

                    // Note: This used to have an AnimatedSwitcher, but was removed
                    // because of https://github.com/flutter/flutter/issues/120874
                    Form(key: loginFormKey, child: serverSelectionOrLogin),
                  ],
                ),
              ),
            ),
          ),
        );
      },
    );
  }
}
