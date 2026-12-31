import 'dart:async';
import 'dart:io';

import 'package:device_info_plus/device_info_plus.dart';
import 'package:easy_localization/easy_localization.dart' hide TextDirection;
import 'package:flutter/material.dart';
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/generated/translations.g.dart';
import 'package:immich_mobile/services/pairing.service.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

class PairingLogin extends ConsumerStatefulWidget {
  const PairingLogin({super.key, required this.onManual, required this.onRedeemed});

  final VoidCallback onManual;
  final Future<void> Function(String accessToken, Uri origin) onRedeemed;

  @override
  ConsumerState<PairingLogin> createState() => _PairingLoginState();
}

class _PairingLoginState extends ConsumerState<PairingLogin> {
  PairingInvite? _invite;
  PairingClaim? _claim;
  String? _error;
  bool _busy = false;
  bool _phoneConfirmed = false;
  int _generation = 0;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) {
        _acceptPendingLink(ref.read(pendingPairingInviteProvider));
      }
    });
  }

  @override
  void dispose() {
    _generation++;
    super.dispose();
  }

  void _acceptPendingLink(PairingInvite? invite) {
    if (invite == null) {
      return;
    }
    ref.read(pendingPairingInviteProvider.notifier).state = null;
    _selectInvite(invite);
  }

  void _selectInvite(PairingInvite invite) {
    _generation++;
    setState(() {
      _invite = invite;
      _claim = null;
      _error = null;
      _busy = false;
      _phoneConfirmed = false;
    });
  }

  void _startOver() {
    _generation++;
    setState(() {
      _invite = null;
      _claim = null;
      _error = null;
      _busy = false;
      _phoneConfirmed = false;
    });
  }

  Future<void> _scan() async {
    final invite = await showModalBottomSheet<PairingInvite>(
      context: context,
      isScrollControlled: true,
      builder: (_) => SizedBox(height: MediaQuery.sizeOf(context).height * 0.72, child: const _PairingScanner()),
    );
    if (mounted && invite != null) {
      _selectInvite(invite);
    }
  }

  Future<String> _deviceName() async {
    try {
      final info = DeviceInfoPlugin();
      if (Platform.isAndroid) {
        return (await info.androidInfo).model;
      }
      if (Platform.isIOS) {
        return (await info.iosInfo).name;
      }
    } catch (_) {
      // A generic device label is sufficient for the PC confirmation screen.
    }
    return mounted ? context.t.inhouse_pair_device : 'Phone';
  }

  Future<void> _claimInvite() async {
    final invite = _invite;
    if (invite == null || _busy) {
      return;
    }
    final generation = _generation;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final deviceName = await _deviceName();
      if (!mounted || generation != _generation) {
        return;
      }
      final claim = await ref.read(pairingServiceProvider).claim(invite, deviceName: deviceName);
      if (!mounted || generation != _generation) {
        return;
      }
      setState(() => _claim = claim);
    } on PairingException catch (error) {
      if (mounted && generation == _generation) {
        setState(() => _error = error.message);
      }
    } finally {
      if (mounted && generation == _generation) {
        setState(() => _busy = false);
      }
    }
  }

  Future<void> _confirmOnPhone() async {
    final invite = _invite;
    final claim = _claim;
    if (invite == null || claim == null || _busy) {
      return;
    }
    if (DateTime.now().toUtc().isAfter(claim.expiresAt)) {
      setState(() => _error = 'inhouse_pair_expired');
      return;
    }
    final generation = _generation;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final status = await ref.read(pairingServiceProvider).confirm(invite, claim);
      if (!mounted || generation != _generation) {
        return;
      }
      if (status.isTerminal) {
        throw const PairingException('inhouse_pair_expired');
      }
      setState(() {
        _phoneConfirmed = true;
        _busy = false;
      });
      unawaited(_pollAndRedeem(invite, claim, generation));
    } on PairingException catch (error) {
      if (mounted && generation == _generation) {
        setState(() {
          _busy = false;
          _error = error.message;
        });
      }
    }
  }

  Future<void> _pollAndRedeem(PairingInvite invite, PairingClaim claim, int generation) async {
    try {
      while (mounted && generation == _generation) {
        if (DateTime.now().toUtc().isAfter(claim.expiresAt)) {
          throw const PairingException('inhouse_pair_expired');
        }
        final service = ref.read(pairingServiceProvider);
        final status = await service.status(invite, claim);
        if (!mounted || generation != _generation) {
          return;
        }
        if (status.isTerminal) {
          throw const PairingException('inhouse_pair_expired');
        }
        if (status.status == 'ready') {
          final accessToken = await service.redeem(invite, claim);
          if (!mounted || generation != _generation) {
            return;
          }
          await widget.onRedeemed(accessToken, invite.origin);
          return;
        }
        await Future<void>.delayed(const Duration(seconds: 2));
      }
    } on PairingException catch (error) {
      if (mounted && generation == _generation) {
        setState(() {
          _phoneConfirmed = false;
          _error = error.message;
        });
      }
    } catch (_) {
      if (mounted && generation == _generation) {
        setState(() {
          _phoneConfirmed = false;
          _error = 'inhouse_pair_failed';
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    ref.listen<PairingInvite?>(pendingPairingInviteProvider, (_, invite) => _acceptPendingLink(invite));

    final invite = _invite;
    final claim = _claim;
    final text = context.t;
    final theme = Theme.of(context);
    final title = theme.textTheme.titleLarge?.copyWith(fontWeight: FontWeight.w500);
    final detail = theme.textTheme.bodyMedium?.copyWith(color: theme.colorScheme.onSurfaceVariant);
    final action = FilledButton.styleFrom(
      minimumSize: const Size(0, 52),
      textStyle: theme.textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w500),
    );
    return Column(
      mainAxisSize: MainAxisSize.min,
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (invite == null) ...[
          Text(text.inhouse_pair_instruction, textAlign: TextAlign.center, style: detail),
          const SizedBox(height: 28),
          FilledButton.icon(
            onPressed: _scan,
            style: action,
            icon: const Icon(Icons.qr_code_scanner_rounded),
            label: Text(text.inhouse_pair_scan),
          ),
          const SizedBox(height: 8),
          TextButton(onPressed: widget.onManual, child: Text(text.inhouse_pair_manual)),
        ] else if (claim == null) ...[
          Text(text.inhouse_pair_server, textAlign: TextAlign.center, style: title),
          const SizedBox(height: 8),
          SelectableText(invite.origin.toString(), textAlign: TextAlign.center, style: theme.textTheme.bodyLarge),
          const SizedBox(height: 24),
          FilledButton(onPressed: _busy ? null : _claimInvite, style: action, child: Text(text.inhouse_pair_proceed)),
        ] else ...[
          Text(
            _phoneConfirmed ? text.inhouse_pair_waiting : text.inhouse_pair_match,
            textAlign: TextAlign.center,
            style: title,
          ),
          const SizedBox(height: 14),
          Semantics(
            label: claim.code.split('').join(' '),
            excludeSemantics: true,
            child: FittedBox(
              fit: BoxFit.scaleDown,
              child: Text(
                claim.code,
                textDirection: TextDirection.ltr,
                style: theme.textTheme.displaySmall?.copyWith(
                  fontSize: 38,
                  letterSpacing: 6,
                  fontWeight: FontWeight.w500,
                  color: theme.colorScheme.primary,
                  fontFeatures: const [FontFeature.tabularFigures()],
                ),
              ),
            ),
          ),
          const SizedBox(height: 14),
          Text(claim.pcDeviceName, textAlign: TextAlign.center, style: theme.textTheme.titleSmall),
          Text(invite.origin.host, textAlign: TextAlign.center, style: detail),
          Text(claim.accountName, textAlign: TextAlign.center, style: theme.textTheme.titleSmall),
          Text(claim.accountEmail, textAlign: TextAlign.center, style: detail),
          const SizedBox(height: 22),
          if (!_phoneConfirmed)
            FilledButton(
              onPressed: _busy ? null : _confirmOnPhone,
              style: action,
              child: Text(text.inhouse_pair_approve),
            ),
        ],
        if (_busy || _phoneConfirmed) ...[
          const SizedBox(height: 12),
          const Center(child: CircularProgressIndicator.adaptive()),
        ],
        if (_error != null) ...[
          const SizedBox(height: 16),
          Semantics(
            liveRegion: true,
            child: Text(
              _error!.tr(context: context),
              style: TextStyle(color: theme.colorScheme.error),
              textAlign: TextAlign.center,
            ),
          ),
        ],
        if (invite != null) ...[
          const SizedBox(height: 8),
          TextButton(onPressed: _busy ? null : _startOver, child: Text(text.inhouse_pair_again)),
        ],
      ],
    );
  }
}

class _PairingScanner extends StatefulWidget {
  const _PairingScanner();

  @override
  State<_PairingScanner> createState() => _PairingScannerState();
}

class _PairingScannerState extends State<_PairingScanner> {
  bool _found = false;
  bool _invalid = false;

  void _onDetect(BarcodeCapture capture) {
    if (_found) {
      return;
    }
    for (final barcode in capture.barcodes) {
      final invite = PairingInvite.parse(barcode.rawValue ?? '');
      if (invite != null) {
        _found = true;
        Navigator.of(context).pop(invite);
        return;
      }
    }
    if (!_invalid && capture.barcodes.isNotEmpty) {
      setState(() => _invalid = true);
    }
  }

  @override
  Widget build(BuildContext context) {
    return SafeArea(
      child: Column(
        children: [
          const SizedBox(height: 12),
          Text(context.t.inhouse_pair_point, style: Theme.of(context).textTheme.titleMedium),
          const SizedBox(height: 12),
          Expanded(
            child: MobileScanner(
              onDetect: _onDetect,
              errorBuilder: (context, _) => Center(
                child: Padding(
                  padding: const EdgeInsets.all(20),
                  child: Text(context.t.inhouse_pair_camera, textAlign: TextAlign.center),
                ),
              ),
            ),
          ),
          if (_invalid) Padding(padding: const EdgeInsets.all(12), child: Text(context.t.inhouse_pair_wrong_code)),
          TextButton(onPressed: () => Navigator.of(context).pop(), child: Text(context.t.inhouse_pair_cancel)),
        ],
      ),
    );
  }
}
