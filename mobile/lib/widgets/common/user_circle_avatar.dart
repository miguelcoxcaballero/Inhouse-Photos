import 'package:flutter/material.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/domain/models/user.model.dart';
import 'package:immich_mobile/entities/store.entity.dart';
import 'package:immich_mobile/presentation/widgets/images/remote_image_provider.dart';

class UserCircleAvatar extends ConsumerWidget {
  final UserDto user;
  final double size;
  final bool hasBorder;
  final double opacity;

  const UserCircleAvatar({super.key, this.size = 44, this.hasBorder = false, this.opacity = 1, required this.user});

  factory UserCircleAvatar.fromUser({
    required User user,
    double size = 44,
    bool hasBorder = false,
    double opacity = 1,
  }) => .new(
    user: .new(
      id: user.id,
      email: user.email,
      name: user.name,
      profileChangedAt: user.profileChangedAt,
      hasProfileImage: user.hasProfileImage,
      avatarColor: user.avatarColor,
    ),
    size: size,
    hasBorder: hasBorder,
    opacity: opacity,
  );

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final userAvatarColor = user.avatarColor.toColor().withValues(alpha: opacity);
    final textColor = (user.avatarColor.toColor().computeLuminance() > 0.5 ? Colors.black : Colors.white).withValues(
      alpha: opacity,
    );

    final name = user.name.trim();
    final fallback = Center(
      child: name.isEmpty
          ? Icon(Icons.person_outline_rounded, size: size * .60, color: textColor)
          : FittedBox(
              fit: BoxFit.scaleDown,
              child: Text(
                name.characters.first.toUpperCase(),
                maxLines: 1,
                style: Theme.of(context).textTheme.titleMedium?.copyWith(
                  fontSize: size * .46,
                  fontWeight: FontWeight.w500,
                  color: textColor,
                  height: 1.15,
                ),
              ),
            ),
    );

    return Tooltip(
      message: user.name,
      child: UnconstrainedBox(
        child: Container(
          width: size,
          height: size,
          decoration: BoxDecoration(
            color: userAvatarColor,
            shape: BoxShape.circle,
            border: hasBorder ? Border.all(color: userAvatarColor.withValues(alpha: opacity), width: 1.5) : null,
          ),
          child: user.hasProfileImage
              ? ClipRRect(
                  borderRadius: BorderRadius.all(Radius.circular(size / 2)),
                  child: Image(
                    fit: BoxFit.cover,
                    width: size,
                    height: size,
                    image: RemoteImageProvider(
                      url:
                          '${Store.get(StoreKey.serverEndpoint)}/users/${user.id}/profile-image?d=${user.profileChangedAt.millisecondsSinceEpoch}',
                    ),
                    errorBuilder: (context, error, stackTrace) => fallback,
                    color: Colors.white.withValues(alpha: opacity),
                    colorBlendMode: BlendMode.modulate,
                  ),
                )
              : fallback,
        ),
      ),
    );
  }
}
