import 'dart:async';

import 'package:easy_localization/easy_localization.dart';
import 'package:flutter/material.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/timeline.model.dart';
import 'package:immich_mobile/extensions/build_context_extensions.dart';
import 'package:immich_mobile/extensions/datetime_extensions.dart';
import 'package:immich_mobile/extensions/theme_extensions.dart';
import 'package:immich_mobile/providers/haptic_feedback.provider.dart';
import 'package:immich_mobile/providers/infrastructure/readonly_mode.provider.dart';
import 'package:immich_mobile/providers/infrastructure/timeline.provider.dart';
import 'package:immich_mobile/providers/timeline/multiselect.provider.dart';

class TimelineHeader extends HookConsumerWidget {
  final Bucket bucket;
  final HeaderType header;
  final double height;
  final int assetOffset;

  const TimelineHeader({
    super.key,
    required this.bucket,
    required this.header,
    required this.height,
    required this.assetOffset,
  });

  String _formatMonth(DateTime date) {
    final formatter = date.year == DateTime.now().year
        ? DateFormat.MMMM(resolvedDateTimeLocale())
        : DateFormat.yMMMM(resolvedDateTimeLocale());
    return formatter.format(date);
  }

  String _formatYear(BuildContext context, DateTime date) {
    return DateFormat.y(context.locale.toLanguageTag()).format(date);
  }

  String _formatDay(BuildContext context, DateTime date) {
    final today = DateTime.now();
    if (DateUtils.isSameDay(date, today)) {
      return 'inhouse_today'.tr();
    }
    if (DateUtils.isSameDay(date, DateTime(today.year, today.month, today.day - 1))) {
      return 'inhouse_yesterday'.tr();
    }
    final locale = context.locale.toLanguageTag();
    return (date.year == today.year ? DateFormat.MMMEd(locale) : DateFormat.yMMMEd(locale)).format(date);
  }

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    if (bucket is! TimeBucket || header == HeaderType.none) {
      return const SizedBox.shrink();
    }

    final date = (bucket as TimeBucket).date;
    final isYearHeader = header == HeaderType.year;
    final isMonthHeader = header == HeaderType.month || header == HeaderType.monthAndDay;
    final isDayHeader = header == HeaderType.day || header == HeaderType.monthAndDay;

    return Padding(
      padding: EdgeInsets.only(top: isMonthHeader || isYearHeader ? 8.0 : 0.0, left: 12.0, right: 12.0),
      child: SizedBox(
        height: height,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          mainAxisAlignment: MainAxisAlignment.spaceEvenly,
          children: [
            if (isYearHeader)
              Text(
                _formatYear(context, date),
                style: context.textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.w700),
              ),
            if (isMonthHeader)
              Row(
                children: [
                  Text(
                    toBeginningOfSentenceCase(_formatMonth(date)),
                    style: context.textTheme.labelLarge?.copyWith(fontSize: 24),
                  ),
                  const Spacer(),
                  if (header != HeaderType.monthAndDay) _BulkSelectIconButton(bucket: bucket, assetOffset: assetOffset),
                ],
              ),
            if (isDayHeader)
              Row(
                children: [
                  Text(
                    toBeginningOfSentenceCase(_formatDay(context, date)),
                    style: context.textTheme.labelLarge?.copyWith(fontSize: 16, fontWeight: FontWeight.w600),
                  ),
                  const Spacer(),
                  _BulkSelectIconButton(bucket: bucket, assetOffset: assetOffset),
                ],
              ),
          ],
        ),
      ),
    );
  }
}

class _BulkSelectIconButton extends ConsumerWidget {
  final Bucket bucket;
  final int assetOffset;

  const _BulkSelectIconButton({required this.bucket, required this.assetOffset});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    if (ref.watch(readonlyModeProvider)) {
      return const SizedBox.shrink();
    }
    // No exceptions or retained per-bucket lists while browsing a large
    // library. Only read a range when selection can actually cover it.
    final timeline = ref.watch(timelineServiceProvider);
    final isAllSelected = ref.watch(
      multiSelectProvider.select((state) {
        final count = bucket.assetCount;
        return count > 0 &&
            state.selectedAssets.length >= count &&
            timeline.hasRange(assetOffset, count) &&
            timeline.getAssets(assetOffset, count).every(state.selectedAssets.contains);
      }),
    );
    return IconButton(
      tooltip: 'select_all'.tr(),
      onPressed: () {
        unawaited(ref.read(multiSelectProvider.notifier).toggleBucketSelection(assetOffset, bucket.assetCount));
        ref.read(hapticFeedbackProvider.notifier).heavyImpact();
      },
      icon: isAllSelected
          ? Icon(Icons.check_circle_rounded, size: 26, color: context.primaryColor)
          : Icon(Icons.circle_outlined, size: 21, color: context.colorScheme.onSurfaceSecondary),
    );
  }
}
