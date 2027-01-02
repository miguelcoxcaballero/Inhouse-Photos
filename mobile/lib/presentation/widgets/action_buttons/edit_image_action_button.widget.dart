import 'dart:async';
import 'dart:io';

import 'package:flutter/material.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/exif.model.dart';
import 'package:immich_mobile/extensions/translate_extensions.dart';
import 'package:immich_mobile/presentation/pages/edit/media_edit.page.dart';
import 'package:immich_mobile/presentation/widgets/action_buttons/base_action_button.widget.dart';
import 'package:immich_mobile/providers/asset_viewer/asset_viewer.provider.dart';
import 'package:immich_mobile/providers/background_sync.provider.dart';
import 'package:immich_mobile/providers/infrastructure/asset.provider.dart';
import 'package:logging/logging.dart';

class EditImageActionButton extends ConsumerWidget {
  const EditImageActionButton({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final currentAsset = ref.watch(assetViewerProvider.select((s) => s.currentAsset));

    Future<void> onPress() async {
      if (currentAsset == null) {
        return;
      }
      if (Platform.isAndroid) {
        final sync = ref.read(backgroundSyncProvider);
        ExifInfo? metadata;
        try {
          metadata = await ref.read(assetServiceProvider).watchExif(currentAsset).first;
        } catch (error, stack) {
          Logger('MediaEditor').warning('Could not read library metadata; using embedded metadata', error, stack);
        }
        if (!context.mounted) {
          return;
        }
        final saved = await Navigator.of(context).push<bool>(
          MaterialPageRoute(
            builder: (_) => MediaEditPage(asset: currentAsset, metadata: metadata),
          ),
        );
        if (saved == true) {
          unawaited(() async {
            try {
              await sync.syncLocal();
              await sync.hashAssets();
            } catch (error, stack) {
              // The copy already exists in MediaStore. A later sync can discover it.
              Logger('MediaEditor').warning('Could not refresh edited copy', error, stack);
            }
          }());
        }
        return;
      }
    }

    return BaseActionButton(
      iconData: Icons.tune_rounded,
      label: "edit".t(context: context),
      onPressed: onPress,
    );
  }
}
