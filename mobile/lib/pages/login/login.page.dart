import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/routing/router.dart';
import 'package:immich_mobile/utils/inhouse_app_version.dart';
import 'package:immich_mobile/widgets/forms/login/login_form.dart';

@RoutePage()
class LoginPage extends StatelessWidget {
  const LoginPage({super.key});

  @override
  Widget build(BuildContext context) {
    final text = context.t;
    return Scaffold(
      body: SafeArea(
        child: Column(
          children: [
            Align(
              alignment: AlignmentDirectional.centerEnd,
              child: PopupMenuButton<String>(
                icon: const Icon(Icons.more_vert_rounded),
                onSelected: (_) => context.pushRoute(const AppLogRoute()),
                itemBuilder: (_) => [
                  PopupMenuItem<String>(value: 'logs', child: Text(text.inhouse_pair_diagnostics)),
                  PopupMenuItem<String>(
                    enabled: false,
                    child: FutureBuilder(
                      future: InhouseAppVersion.read(),
                      builder: (context, snapshot) =>
                          Text([text.inhouse_pair_version, ?snapshot.data?.displayVersion].join(' ')),
                    ),
                  ),
                ],
              ),
            ),
            Expanded(child: LoginForm()),
          ],
        ),
      ),
    );
  }
}
