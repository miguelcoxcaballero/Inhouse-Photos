import 'dart:async';

import 'package:flutter/material.dart';
import 'package:http/http.dart' as http;
import 'package:hooks_riverpod/hooks_riverpod.dart';
import 'package:immich_mobile/domain/models/store.model.dart';
import 'package:immich_mobile/entities/store.entity.dart';
import 'package:immich_mobile/extensions/build_context_extensions.dart';
import 'package:immich_mobile/providers/auth.provider.dart';
import 'package:immich_mobile/services/server_management.service.dart';
import 'package:immich_mobile/services/manager_update.service.dart';
import 'package:immich_mobile/services/runtime_update.service.dart';
import 'package:immich_mobile/services/system_update.service.dart';
import 'package:immich_mobile/utils/bytes_units.dart';
import 'package:immich_mobile/widgets/settings/server_updates_settings.dart';

class ServerManagementSettings extends ConsumerStatefulWidget {
  const ServerManagementSettings({
    super.key,
    this.service,
    this.managerUpdateService,
    this.runtimeUpdateService,
    this.systemUpdateService,
    this.updateElapsed,
  });

  final ServerManagementService? service;
  final ManagerUpdateService? managerUpdateService;
  final RuntimeUpdateService? runtimeUpdateService;
  final SystemUpdateService? systemUpdateService;
  final Duration Function()? updateElapsed;

  @override
  ConsumerState<ServerManagementSettings> createState() => _ServerManagementSettingsState();
}

class _ServerManagementSettingsState extends ConsumerState<ServerManagementSettings> with WidgetsBindingObserver {
  http.Client? _client;
  late final ServerManagementService _service;
  late final ManagerUpdateService _managerUpdateService;
  late final RuntimeUpdateService _runtimeUpdateService;
  late final SystemUpdateService _systemUpdateService;
  ServerManagementStatus? _status;
  ServerManagementException? _error;
  bool _loading = false;
  (Uri, String)? _statusSession;
  bool _acting = false;
  bool _updating = false;
  int _refreshGeneration = 0;
  Timer? _poll;
  bool _foreground = true;
  int _failures = 0;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _client = widget.service == null ? http.Client() : null;
    _service = widget.service ?? ServerManagementService(_client!);
    _managerUpdateService = widget.managerUpdateService ?? ManagerUpdateService(_service.client);
    _runtimeUpdateService = widget.runtimeUpdateService ?? RuntimeUpdateService(_service.client);
    _systemUpdateService = widget.systemUpdateService ?? SystemUpdateService(_service.client);
    unawaited(_refresh());
  }

  @override
  void dispose() {
    _poll?.cancel();
    WidgetsBinding.instance.removeObserver(this);
    _client?.close();
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    _poll?.cancel();
    if (_foreground) {
      unawaited(_refresh());
    }
  }

  void _scheduleRefresh() {
    _poll?.cancel();
    if (!mounted || !_foreground || (_error != null && !_error!.canRetry)) {
      return;
    }
    final seconds = _error != null ? (15 * _failures).clamp(15, 60) : (_status?.busy == true ? 5 : 15);
    _poll = Timer(Duration(seconds: seconds), () => unawaited(_refresh()));
  }

  Uri? get _url => ServerManagementService.urlForEndpoint(Store.tryGet(StoreKey.serverEndpoint));
  String? get _token => Store.tryGet(StoreKey.accessToken);
  String _capacity(int bytes) {
    final value = formatBytes(bytes.clamp(0, 0x7fffffffffffffff)).replaceFirst('.0 ', ' ');
    return _text(value, value.replaceFirst('.', ','));
  }

  String _text(String en, String es) => Localizations.localeOf(context).languageCode == 'es' ? es : en;

  Future<void> _refresh() async {
    if (!mounted || !_foreground || _loading || !ref.read(authProvider).isAdmin) {
      return;
    }
    _poll?.cancel();
    final url = _url;
    final token = _token;
    if (_statusSession != null && _statusSession != (url, token)) {
      _status = null;
      _statusSession = null;
      _error = null;
      _failures = 0;
    }
    if (url == null || token == null || token.isEmpty) {
      if (mounted && _url == url && _token == token) {
        setState(() {
          _error = const ServerManagementException(
            'Connect to your HTTPS server as an administrator.',
            failure: ServerManagementFailure.authentication,
          );
        });
      }
      return;
    }
    setState(() {
      _loading = true;
      _refreshGeneration++;
    });
    try {
      final status = await _service.read(url, token);
      if (mounted && _url == url && _token == token) {
        setState(() {
          _statusSession = (url, token);
          _status = status;
          _error = null;
          _failures = 0;
        });
      }
    } on ServerManagementException catch (error) {
      if (mounted && _url == url && _token == token) {
        setState(() {
          _error = error;
          _failures++;
        });
      }
    } finally {
      if (mounted) {
        setState(() => _loading = false);
        if (_url != url || _token != token) {
          unawaited(_refresh());
        } else {
          _scheduleRefresh();
        }
      }
    }
  }

  String _failure(ServerManagementException error, {bool action = false}) {
    if (Localizations.localeOf(context).languageCode != 'es') {
      return error.message;
    }
    return switch (error.failure) {
      ServerManagementFailure.authentication => 'Vuelve a entrar como administrador.',
      ServerManagementFailure.configuration => 'Abre Fotos en el PC para revisar la conexión.',
      ServerManagementFailure.invalidResponse => 'Actualiza Fotos en el PC y vuelve a intentarlo.',
      ServerManagementFailure.rejected => 'El PC rechazó el cambio. Comprueba el estado en Fotos.',
      _ when action => 'No se pudo confirmar el cambio. Comprueba el PC antes de repetirlo.',
      _ => 'Abre Fotos en el PC. Volveremos a intentarlo.',
    };
  }

  // A confirmation belongs to the account, PC and backup drive that were
  // on screen when the dialog opened. Polling can change any of them.
  bool _canApply(Uri url, String token, String? destination, {bool cancel = false}) {
    final current = _status;
    return mounted &&
        _foreground &&
        !_updating &&
        !_loading &&
        !_acting &&
        _error == null &&
        current != null &&
        _statusSession == (url, token) &&
        _url == url &&
        _token == token &&
        ref.read(authProvider).isAdmin &&
        current.backupDestination == destination &&
        (cancel ? current.backupRunning : !current.busy && !current.backupRunning);
  }

  Future<bool> _confirm(String title, String detail) async =>
      await showDialog<bool>(
        context: context,
        builder: (context) => AlertDialog(
          title: Text(title),
          content: Text(detail),
          actions: [
            TextButton(onPressed: () => Navigator.pop(context, false), child: Text(_text('Cancel', 'Cancelar'))),
            FilledButton(onPressed: () => Navigator.pop(context, true), child: Text(_text('Continue', 'Continuar'))),
          ],
        ),
      ) ??
      false;

  Future<void> _act(ServerManagementAction action, String title, String detail) async {
    final url = _url;
    final token = _token;
    final destination = _status?.backupDestination;
    if (_acting ||
        _updating ||
        _loading ||
        _error != null ||
        url == null ||
        token == null ||
        !await _confirm(title, detail) ||
        !_canApply(url, token, destination, cancel: action == ServerManagementAction.cancelBackup)) {
      return;
    }
    setState(() => _acting = true);
    try {
      await _service.act(url, token, action);
      await _refresh();
    } on ServerManagementException catch (error) {
      if (mounted && _url == url && _token == token) {
        context.scaffoldMessenger.showSnackBar(SnackBar(content: Text(_failure(error, action: true))));
      }
    } finally {
      if (mounted) {
        setState(() => _acting = false);
      }
    }
  }

  Future<void> _chooseBackupDrive(ServerManagementStatus status) async {
    if (_acting || _updating || _loading || _error != null) {
      return;
    }
    final url = _url;
    final token = _token;
    if (url == null || token == null) {
      return;
    }
    final choices = status.disks.where((disk) => disk.canUseForBackup).toList();
    if (choices.isEmpty) {
      return;
    }
    final root = await showModalBottomSheet<String>(
      context: context,
      showDragHandle: true,
      builder: (context) => SafeArea(
        child: ListView(
          shrinkWrap: true,
          children: [
            ListTile(
              title: Text(_text('Backup drive', 'Disco para la copia')),
              subtitle: Text(
                _text('Choose another drive, not the photo library drive.', 'Elige un disco distinto al de tus fotos.'),
              ),
            ),
            for (final disk in choices)
              ListTile(
                leading: Icon(disk.isBackup ? Icons.check_circle_rounded : Icons.sd_storage_outlined),
                title: Text('${disk.root} ${disk.name}'),
                subtitle: Text(_text('${_capacity(disk.free)} free', '${_capacity(disk.free)} libres')),
                onTap: () => Navigator.pop(context, disk.root),
              ),
          ],
        ),
      ),
    );
    if (root == null || root == status.backupDestination || !mounted) {
      return;
    }
    if (!await _confirm(
          _text('Use $root for backups?', '¿Guardar las copias en $root?'),
          _text(
            'This changes only the destination for future backups. Existing photos and backups will not be moved or deleted.',
            'Solo cambia el destino de las próximas copias. Las fotos y las copias anteriores se quedan donde están.',
          ),
        ) ||
        !_canApply(url, token, status.backupDestination) ||
        !_status!.disks.any((disk) => disk.root == root && disk.canUseForBackup)) {
      return;
    }
    setState(() => _acting = true);
    try {
      await _service.selectBackupDrive(url, token, root);
      await _refresh();
    } on ServerManagementException catch (error) {
      if (mounted && _url == url && _token == token) {
        context.scaffoldMessenger.showSnackBar(SnackBar(content: Text(_failure(error, action: true))));
      }
    } finally {
      if (mounted) {
        setState(() => _acting = false);
      }
    }
  }

  String _date(String utc) {
    final value = DateTime.tryParse(utc);
    if (value == null) {
      return _text('Not yet', 'Sin fecha');
    }
    final local = value.toLocal();
    return '${local.day}/${local.month}/${local.year} · ${local.hour.toString().padLeft(2, '0')}:${local.minute.toString().padLeft(2, '0')}';
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(authProvider.select((auth) => (auth.userId, auth.isAdmin)), (_, identity) {
      if (identity.$2) {
        unawaited(_refresh());
      }
    });
    if (!ref.watch(authProvider).isAdmin) {
      return Center(
        child: Text(
          _text(
            'Administrator access is required to manage the PC.',
            'Necesitas una cuenta de administrador para gestionar el PC.',
          ),
        ),
      );
    }
    final sameSession = _statusSession == (_url, _token);
    final status = sameSession ? _status : null;
    final unavailable = !sameSession || _loading || _error != null;
    final largeText = MediaQuery.textScalerOf(context).scale(16) > 22;
    final working = _acting || _updating || unavailable || status?.busy == true;
    return RefreshIndicator(
      onRefresh: _refresh,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.only(bottom: 80),
        children: [
          ListTile(
            leading: Icon(
              _error != null
                  ? Icons.cloud_off_rounded
                  : status?.serverOnline == true
                  ? Icons.check_circle_rounded
                  : Icons.dns_outlined,
              color: _error != null
                  ? context.colorScheme.error
                  : status?.serverOnline == true
                  ? context.colorScheme.primary
                  : context.colorScheme.onSurfaceVariant,
            ),
            title: Text(
              _error != null
                  ? _text('PC unavailable', 'PC no disponible')
                  : status == null
                  ? _text('Windows server', 'Tu ordenador')
                  : status.serverOnline
                  ? _text('Server online', 'PC conectado')
                  : _text('Server unavailable', 'Fotos sin conexión'),
            ),
            subtitle: !_loading && _error == null && status != null
                ? null
                : Text(
                    _loading
                        ? _text('Checking connection…', 'Conectando…')
                        : _error != null
                        ? status == null
                              ? _text('Connection could not be confirmed', 'Comprueba la conexión del PC.')
                              : _text(
                                  'Last known status · Reconnecting to your PC',
                                  'Último estado conocido · Reconectando con el PC',
                                )
                        : _text('Connection not checked yet', 'Esperando al PC…'),
                  ),
            trailing: _loading
                ? const SizedBox.square(dimension: 22, child: CircularProgressIndicator(strokeWidth: 2))
                : IconButton(
                    tooltip: _text('Refresh', 'Actualizar'),
                    onPressed: _refresh,
                    icon: const Icon(Icons.refresh_rounded),
                  ),
          ),
          if (_error != null)
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 8),
              child: Text(_failure(_error!), style: TextStyle(color: context.colorScheme.error)),
            ),
          ServerUpdatesSettings(
            managerUpdateService: _managerUpdateService,
            runtimeUpdateService: _runtimeUpdateService,
            systemUpdateService: _systemUpdateService,
            elapsed: widget.updateElapsed,
            pcVersion: status?.version,
            busy: _acting || status?.busy == true,
            refreshGeneration: _refreshGeneration,
            onUpdatingChanged: (updating) {
              if (mounted) {
                setState(() => _updating = updating);
              }
            },
            onUpdated: () => unawaited(_refresh()),
          ),
          if (status != null) ...[
            if (status.operation.isNotEmpty || status.progress.isNotEmpty)
              ListTile(
                leading: const Icon(Icons.sync_rounded),
                title: Text(
                  status.operation == 'backup'
                      ? _text('Creating full backup', 'Creando la copia…')
                      : _text('Working on the PC', 'Tarea en curso'),
                ),
                subtitle: Text(status.progress.isEmpty ? _text('Please wait…', 'Espera un momento…') : status.progress),
              ),
            if (status.error.isNotEmpty)
              ListTile(
                leading: const Icon(Icons.error_outline_rounded),
                title: Text(_text('Last operation', 'Última operación')),
                subtitle: Text(status.error),
              ),
            const Divider(height: 30),
            _SectionTitle(_text('Storage', 'Almacenamiento')),
            for (final disk in status.disks)
              ListTile(
                leading: Icon(disk.isLibrary ? Icons.photo_library_outlined : Icons.storage_outlined),
                title: Text(
                  [
                    if (disk.isLibrary)
                      _text('Photos', 'Fotos')
                    else if (disk.isBackup)
                      _text('Backup', 'Copia')
                    else if (disk.name.trim().isNotEmpty)
                      disk.name
                    else
                      _text('Drive', 'Disco'),
                    disk.root,
                  ].join(' · '),
                ),
                subtitle: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      disk.total <= 0
                          ? _text('Space unavailable', 'Espacio desconocido')
                          : '${_capacity(disk.free)} ${_text('free of', 'libres de')} ${_capacity(disk.total)}',
                    ),
                    const SizedBox(height: 6),
                    if (disk.total > 0)
                      LinearProgressIndicator(value: ((disk.total - disk.free) / disk.total).clamp(0, 1)),
                  ],
                ),
              ),
            ListTile(
              leading: const Icon(Icons.drive_file_move_outline),
              title: Text(_text('Backup destination', 'Disco para la copia')),
              subtitle: Text(
                status.backupConfigured
                    ? status.backupDestination
                    : status.disks.any((disk) => disk.canUseForBackup)
                    ? _text('Not selected', 'Elige otro disco')
                    : _text('Connect a second drive', 'Conecta un segundo disco al PC'),
              ),
              trailing: const Icon(Icons.chevron_right_rounded),
              enabled: !working && status.disks.any((disk) => disk.canUseForBackup),
              onTap: () => _chooseBackupDrive(status),
            ),
            const Divider(height: 30),
            _SectionTitle(_text('Protection', 'Copia en otro disco')),
            ListTile(
              leading: Icon(status.backupPresent ? Icons.verified_outlined : Icons.backup_outlined),
              title: Text(
                status.backupPresent
                    ? _text('Full backup available', 'Copia completa')
                    : _text('No complete backup available', 'Aún no hay una copia completa'),
              ),
              subtitle: Text(
                status.backupPresent
                    ? _text('Last completed ${_date(status.backupCompletedUtc)}', _date(status.backupCompletedUtc))
                    : _text(
                        'A database snapshot alone is not a photo backup.',
                        'Guarda una segunda copia de tus fotos y vídeos.',
                      ),
              ),
            ),
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 8),
              child: Row(
                children: [
                  Expanded(
                    child: FilledButton.icon(
                      onPressed: unavailable || _acting || _updating
                          ? null
                          : status.backupRunning
                          ? () => _act(
                              ServerManagementAction.cancelBackup,
                              _text('Stop backup?', '¿Detener la copia?'),
                              _text(
                                'Files already copied will be kept, but this backup will not be marked complete.',
                                'Se guardan los archivos ya copiados. La copia quedará incompleta.',
                              ),
                            )
                          : working || !status.backupConfigured
                          ? null
                          : () => _act(
                              ServerManagementAction.startBackup,
                              _text('Create full backup?', '¿Hacer una copia ahora?'),
                              _text(
                                'The PC will copy your photos, videos and database to the selected drive. Nothing will be deleted.',
                                'El PC copiará tus fotos, vídeos y álbumes en el disco elegido. Se conservarán los originales.',
                              ),
                            ),
                      icon: Icon(status.backupRunning ? Icons.stop_rounded : Icons.backup_rounded),
                      label: Text(
                        status.backupRunning
                            ? _text('Stop backup', 'Detener copia')
                            : _text('Back up now', 'Hacer copia'),
                      ),
                    ),
                  ),
                ],
              ),
            ),
            SwitchListTile(
              secondary: largeText ? null : const Icon(Icons.event_repeat_rounded),
              title: Text(_text('Weekly backup', 'Copia semanal')),
              subtitle: Text(
                status.weeklyBackupEnabled
                    ? _text(
                        'Next check ${_date(status.nextBackupUtc)}',
                        'Próxima revisión · ${_date(status.nextBackupUtc)}',
                      )
                    : _text('Runs when the PC and manager are on.', 'Se hace con el PC y Fotos encendidos.'),
              ),
              value: status.weeklyBackupEnabled,
              onChanged: working || !status.backupConfigured
                  ? null
                  : (enabled) => _act(
                      enabled ? ServerManagementAction.enableWeeklyBackup : ServerManagementAction.disableWeeklyBackup,
                      enabled
                          ? _text('Enable weekly backup?', '¿Activar la copia semanal?')
                          : _text('Disable weekly backup?', '¿Desactivar la copia semanal?'),
                      enabled
                          ? _text(
                              'Windows startup will also be enabled so scheduled backups can run.',
                              'Fotos se abrirá al iniciar Windows para hacer las copias.',
                            )
                          : _text('This will not remove any existing backup.', 'Las copias anteriores se conservan.'),
                    ),
            ),
            ExpansionTile(
              key: const PageStorageKey('photos.more_pc_settings'),
              shape: const Border(),
              collapsedShape: const Border(),
              leading: const Icon(Icons.more_horiz_rounded),
              title: Text(_text('More settings', 'Más ajustes')),
              children: [
                ListTile(
                  leading: const Icon(Icons.description_outlined),
                  title: Text(_text('Create database snapshot', 'Guardar álbumes y cuentas')),
                  subtitle: Text(
                    _text(
                      'Saves album and account metadata on the PC; it does not copy photos.',
                      'Solo se guardan los datos de organización, sin fotos.',
                    ),
                  ),
                  enabled: !working,
                  onTap: () => _act(
                    ServerManagementAction.createSnapshot,
                    _text('Create a database snapshot?', '¿Guardar los datos de la biblioteca?'),
                    _text(
                      'This is for recovery of metadata only, not a full photo backup.',
                      'Podrás recuperar los álbumes y las cuentas. Esta copia no incluye las fotos.',
                    ),
                  ),
                ),
                SwitchListTile(
                  secondary: largeText ? null : const Icon(Icons.power_settings_new_rounded),
                  title: Text(_text('Start with Windows', 'Abrir Fotos con Windows')),
                  subtitle: Text(
                    _text(
                      'Keeps the server and scheduled backups supervised after sign-in.',
                      'Permite hacer copias al iniciar sesión.',
                    ),
                  ),
                  value: status.startupEnabled,
                  onChanged: working || !status.startupKnown
                      ? null
                      : (enabled) => _act(
                          enabled ? ServerManagementAction.enableStartup : ServerManagementAction.disableStartup,
                          enabled
                              ? _text('Start with Windows?', '¿Abrir Fotos con Windows?')
                              : _text('Stop starting with Windows?', '¿Dejar de abrir Fotos con Windows?'),
                          enabled
                              ? _text(
                                  'The manager will launch automatically at sign-in.',
                                  'Fotos se abrirá al iniciar sesión.',
                                )
                              : _text(
                                  'The photo server will not be stopped now. Disable weekly backup first if it is active.',
                                  'Fotos seguirá funcionando hasta que la cierres. Si usas la copia semanal, desactívala primero.',
                                ),
                        ),
                ),
                Padding(
                  padding: const EdgeInsets.fromLTRB(18, 14, 18, 0),
                  child: Text(
                    _text(
                      'Physical disk and RAID changes must be confirmed on the PC. They cannot be applied remotely.',
                      'Para cambiar los discos o configurar RAID, usa el PC.',
                    ),
                  ),
                ),
              ],
            ),
          ],
        ],
      ),
    );
  }
}

class _SectionTitle extends StatelessWidget {
  const _SectionTitle(this.text);
  final String text;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.fromLTRB(18, 0, 18, 6),
    child: Text(text, style: context.textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w700)),
  );
}
