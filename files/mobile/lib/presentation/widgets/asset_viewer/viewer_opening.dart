import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/presentation/widgets/images/sharp_preview_cache.dart';
import 'package:immich_mobile/widgets/common/immich_loading_indicator.dart';

/// A dense grid keeps thumbnails in sheets, outside Flutter's image cache.
/// Show only the tapped cell while the viewer request runs independently.
class ViewerOpening extends StatefulWidget {
  const ViewerOpening({super.key, required this.asset, required this.retry});

  final BaseAsset asset;
  final Widget retry;

  @override
  State<ViewerOpening> createState() => _ViewerOpeningState();
}

class _ViewerOpeningState extends State<ViewerOpening> {
  late SharpPreviewLease _preview;
  late Timer _deadline;
  bool _slow = false;

  @override
  void initState() {
    super.initState();
    _start();
  }

  void _start() {
    _preview = sharpPreviewCache.take([sharpPreviewKey(widget.asset)]);
    _slow = false;
    _deadline = Timer(const Duration(seconds: 8), () => setState(() => _slow = true));
  }

  @override
  void didUpdateWidget(ViewerOpening oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (sharpPreviewKey(oldWidget.asset) != sharpPreviewKey(widget.asset)) {
      _release();
      _start();
    }
  }

  void _release() {
    _deadline.cancel();
    _preview.dispose();
  }

  @override
  void dispose() {
    _release();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final cell = _preview.cells[0];
    final feedback = _slow ? widget.retry : const Center(child: ImmichLoadingIndicator());
    if (cell == null) {
      return feedback;
    }

    return LayoutBuilder(
      builder: (context, bounds) {
        // Avoid scaling a tiny square from the atlas to the full screen.
        final limit = math.min(bounds.maxWidth * .74, bounds.maxHeight * .64);
        final extent = math.min(limit, (cell.pixels * 2.5).clamp(104.0, 280.0));
        return Stack(
          alignment: Alignment.center,
          children: [
            RepaintBoundary(
              child: CustomPaint(size: Size.square(extent), painter: SharpPreviewPainter(cell)),
            ),
            Align(
              alignment: Alignment.bottomCenter,
              child: SafeArea(
                minimum: const EdgeInsets.only(bottom: 12),
                child: SizedBox.square(dimension: 52, child: feedback),
              ),
            ),
          ],
        );
      },
    );
  }
}
