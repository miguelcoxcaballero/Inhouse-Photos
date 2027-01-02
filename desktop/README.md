# Inhouse Photos Server for Windows

Native WPF management application for an existing Inhouse Photos library or a
compatible installation.
It adopts the existing Compose project without replacing images, accounts or
volumes. Closing the app does not stop the server. No credentials are embedded
in the executable. Requires Windows 10/11 with .NET Framework 4.8.

Build using `powershell -File desktop/build.ps1`. Run `--self-test` for non-mutating
checks. `--render-preview PATH.png` renders the application's own window offscreen.
The build downloads QRCoder 1.8.0 from NuGet, verifies the pinned SHA-512 from
NuGet's catalog, and embeds its .NET Framework DLL in the manager and installer.
The installed program does not need a QR service or a separate DLL.

Connect mobile now starts a three-minute, one-use QR invite after an admin signs
in once on the PC. Windows protects the saved session using current-user DPAPI.
Manual setup does not store a password. Quick setup separately protects its generated
initial password for recovery from Settings on the same Windows account. The QR uses the public
`/vincular` landing page with the configured HTTPS server origin and invite in
the URL fragment. Pairing API calls go only to the manager's loopback endpoint.
Both devices must show the same six-digit code before the PC authorizes the
phone. The page supports expiry and cancellation. Manual address-and-password
connection remains available under a secondary disclosure. New-server setup
stores its already-verified admin session for this flow when possible.

## Manager 3.1.119

The [Google import](GOOGLE.md) keeps case-sensitive Takeout names and albums
separate. A different capitalization can still match one unambiguous original
in the same album. Conflicting metadata is skipped and reported. The change
applies to new imports. It leaves files already stored on the PC untouched.

## Manager 3.1.118

For a new Google [Takeout export](GOOGLE.md), Drive for desktop and the
optional read-only Drive connection track delayed ZIP parts from the same
export. Originals with dates are saved first. The first new original missing
its companion file can wait up to 15 minutes. Confirm a complete set to skip
that wait. The result window can watch for further deliveries for one hour.
Closing it releases the watch and temporary downloads. Files selected in the
browser remain limited to the exact set the user confirmed.

## Manager 3.1.117

The [Google import guide](GOOGLE.md) covers browser, Drive and offline ZIP
delivery. Browser detection only starts on request. The manager snapshots
previous Takeout names, waits for new parts to settle in Downloads and requires
confirmation of the same set before opening it. The optional OAuth client lives
under the settings icon in Import. The Google account stays in the browser.

On repeat imports, the local library checks original checksums in batches.
Before skipping a transfer, the importer verifies that an item belongs to the
signed-in account, is online, and is stored in the managed library. It preserves
trash and private album boundaries. Old servers can still accept original
uploads when the batch endpoint is missing. The engine stays at 3.1.113.

## Manager 3.1.116

The [four-step guide](https://inhouse.miguelcoxcaballero.com/fotos/google/)
opens from the waiting screen without interrupting the import. The read-only
Drive client retries temporary failures during session refresh and archive
checks. The download portal supports keyboard navigation in Help. The server
runtime stays at 3.1.113.

## Manager 3.1.115

The [Google Photos import](GOOGLE.md) can start before the first Takeout
delivery, including an explicitly chosen Drive account. A later part of the
same export triggers a new metadata pass. The manager keeps verified ZIP
streams and local upload receipts for this operation only. Before retrying a
private album it verifies ownership, sharing status and a per-import identifier.
The manager retains server runtime 3.1.113.

The existing public download package also updates the mobile pairing page.
Its code stays in the URL fragment and the OS deep link. The static page
makes no API call and receives only the verified Android download URL.

## Manager 3.1.114

The manager keeps the verified server runtime at 3.1.113. Google Drive for desktop
can be installed from the official Google website. After installation the manager
checks for a single standard mount and asks before starting a new import.
Individual downloads and downloaded ZIPs can be selected without a Google Cloud
client. The Windows file dialog passes only the chosen files to the importer.
[Google Photos import guide](GOOGLE.md)

## Manager 3.1.113

Quick setup uses a fresh child directory and an automatically generated local
administrator account. A pending choice survives a Docker or WSL restart.
Local-only setups leave the remote bridge closed. Existing installations
follow the snapshot and verified adoption path. The new server runtime
replaces the compiled gallery and API and preserves the 3.1.97 database schema.
Runtime recovery recognizes both image identifiers for every supported
durable-upload build and checks the associated source revision.

**Abrir Fotos** can now sign a local browser into a quick-setup library.
The manager checks the managed container and its loopback port first.
The URL fragment contains only a short-lived request ID. The browser
must explicitly join, the desktop user compares six digits and approves,
and only that browser can redeem the result. Existing account logins remain
available. The browser never receives the Windows password.

[Private phone access](CONEXION.md) is optional. Standard HTTPS addresses
still work. A local setup can opt into Tailscale Serve, limited to the
approved PC, private hostname, project and loopback service. The manager
checks the signed Tailscale executable, declines conflicts, runs the
foreground proxy in a job object and stops its own process on exit. It
never enables Funnel or replaces a pre-existing Serve configuration.

Takeout import streams original files from folders and ZIP parts. Capture times,
GPS, descriptions and other attached fields go to an XMP sidecar, with the
matching JSON retained in its own namespace. The local server owns duplicates
and album memberships. Existing photos keep their metadata. A copy imported
through the Google selector may lack geographic data. Prefer Takeout first
for a complete library. The manager never deletes from Google Photos.

Choose **Importar → Toda la biblioteca → Usar archivos ZIP → Obtener mi copia** to open Google's Takeout export page. After saving the
ZIP files, **Buscar en Descargas** identifies the newest dated Takeout series in
the Windows Downloads folder. It checks for visible partial downloads and gaps in
part numbers and reads only the Google Photos product. Compare the file count
with Google's delivery notice, because an absent last part cannot be inferred
from the files on disk. The manager only searches on request. It waits for
confirmation before uploading. Manual ZIP and extracted-folder selection also
work when the browser saves elsewhere or renames the files.

[Full-library import](GOOGLE.md) uses Google's Takeout delivery to Drive.
For a standard Drive for desktop mount or an explicitly chosen account,
**Crear e importar** records
the previous delivery, opens Takeout and waits for a new batch in the mounted
Takeout directory. It handles initial folder creation, gaps and file changes,
then checks the inventory before and after saving. An existing delivery can
be selected manually, including on custom mounts and multiple accounts.
The optional direct flow requires
a desktop OAuth client with Google Drive API enabled. Google Photos Picker
uses the same client with the Picker API enabled. Each flow requests only
its own read-only permission. The Drive scope allows reading the whole
Drive. The product limits queries to owned, non-trashed Takeout filenames
and only downloads the selected archive series. It never follows redirects
with the bearer grant or edits Drive or Google Photos.

Both Drive flows can wait up to seven days while the import window stays open.
Takeout does not expose a final part count. The importer checks consecutive
parts, stability for a new delivery, Drive blob sizes and checksums, and the
inventory after download and upload. The direct connection reuses verified
ZIPs if additional parts arrive during download or import. The upload pauses
before originals without metadata to check for new parts. If a sidecar arrives
after its original was saved, the summary reports a warning. Existing photos
are never overwritten. Private temporary handles are closed on every exit path.
The client configuration stays in current-user DPAPI. Google grants live
only in memory.
The canonical login module is pinned by the separate inhouse-oauth.lock.json.
Run the integration checks with Node 22 and .NET 8 using
`dotnet run --project desktop/tests/PhotoImports`. These tests use a loopback
browser adapter and fake provider and library transports, without a Google account.

## Earlier releases

The per-user installer with SHA-256 validation and versioned files,
installation discovery, health checks, hidden engine start, start
existing services, tray supervisor, opt-in Windows sign-in startup, disk usage,
physical-disk inventory, database snapshots,
copy-only media backup to a separate volume, endpoint validation and mobile linking.
Database snapshots alone are not a backup of the photos. The UI explicitly says
so. Copy-only backups never mirror deletions or overwrite existing files.

Adoption exports a consistent PostgreSQL snapshot, restores it to an isolated,
labelled disposable database, compares asset/user/album counts, and rechecks
container identities and configuration hashes before saving a receipt. Original
containers and media stay in place. Configuration copies use current-user DPAPI.
The database snapshot does not include media files.

Manager 1.2.13 starts the remote management bridge immediately when opened,
including a normal visible launch. It validates and hot-reloads the existing
HTTPS route once per launch or proxy/configuration change, so a saved Caddyfile
is not mistaken for an active route. The photo server remains running.

Manager 1.2.15 detects present USB phones independently of network sharing.
Overview, Connect mobile and Settings show whether Windows sees the cable and
the exact next step. The live web panel at `/descargas/servidor/` uses the
existing administrator web session for read-only diagnostics. USB presence,
network availability and actual transfer are separate: an MTP/charging phone
is not reported as uploading. Detection never changes routes or installs
drivers; the explicit preparation action remains limited to a verified phone
network. The existing mobile version 3.1.93 needs no rebuild for these changes.

Manager 1.2.12 extends the administrator-only HTTPS bridge with read-only
server, drive and backup status, plus fixed actions for full backup, weekly
schedule, snapshot, backup-drive selection and Windows startup. The mobile app
cannot send an arbitrary command or filesystem path. Physical disk and RAID
changes remain on the PC because they can irreversibly affect data.

Manager 1.2.7 keeps the same five destinations and publishes a private-network
route for the mobile uploader. The phone still authenticates the public HTTPS
hostname; the manager only refreshes the computer's LAN address, and public
access remains the fallback. New managed servers include the discovery route.

Manager 1.2.11 checks `windows-server-update.json` over HTTPS, verifies the
published installer SHA-256, embedded version and payload, and offers an Update
button in Settings. A helper waits for the manager to exit, switches only its
versioned executable, then reopens it. Docker, Caddy and media are not stopped.
The manager also exposes a narrowly scoped remote update route through Caddy.
Only a signed-in server administrator can read its status or request the latest
published manager version; the phone cannot choose a command, URL or version.
Caddy supplies a per-installation bridge secret, and the manager validates the
administrator token against the local photo API. The route is inserted only
after validation, hot-reloaded, and reflected in the adoption receipt. A
failed route change restores the prior Caddyfile. If the manager installation
fails, the previous verified executable is reopened. The photo API remains
independent of the manager throughout the hand-off.

Inhouse Photos 3.1.97 uses one public version for Android and Windows and one
**Update** button in **Settings > Server management**. The PC installs the
required components and persists the continuation before its manager restarts;
the phone can disconnect without cancelling it. Completion requires the real
engine identity, health, installation receipt and recovery journal to agree.
Interrupted operations have bounded automatic retries, with the same button
available to continue. Windows PowerShell 5.1's normal native stderr progress
is handled separately from JSON output and failure exit codes. An already
blocked 1.2.17 installation needs a one-time Windows installer repair because
that old executable rejects its own remote upgrade while a journal is pending.
The engine restart briefly interrupts the photo API. See
[SERVER-RUNTIME-UPDATES.md](SERVER-RUNTIME-UPDATES.md) for the identity checks
and recovery rules.

Version 3.1.97 bounds Docker commands and inherited pipes, owns native client
descendants through a Windows job, and preserves interrupted 3.1.96 operations
for verified recovery. The mobile button can check stalled progress without
starting another operation. The manager independently refreshes the existing
public download portal from verified manifests, including during engine
recovery; custom pages and Caddy configuration remain protected.

Manager 1.2.5 uses five clear destinations: Overview, Connect mobile, Backups,
Storage, and Settings. Its layout gives the server state one primary action,
shows space and backup facts without nested cards, and moves technical controls
out of the everyday flow. Page and setup-step transitions are brief and respect
Windows reduced-motion preferences. The installer, existing-library adoption,
and new-server wizard follow the same visual hierarchy. Windows and the setup
wizard fit within the available desktop area at higher display scaling. A
loopback-only new server is never offered as a mobile address; the HTTPS
address can be configured from the main Settings page. Changing backup
destination leaves the previous copy visible but marks the selected destination
as pending until a full backup completes there.

For an already linked server, the manager accepts routine replacement of the
web, machine-learning, Redis, and Caddy containers and images. It still requires
the original Compose project and service set, every storage mount, the database
image, and configuration-file hashes to match the migration receipt. The database
must retain a writable persistent mount at `/var/lib/postgresql/data`, and the
web server a writable persistent media mount at `/data`. During a
new migration snapshot, the exact container IDs and images must remain unchanged.

Manager 1.2.0 introduced four main areas: Overview, Backups, Storage, and Settings.
The overview prioritizes local availability, free space on the actual library
disk, the last completed full backup, and a contextual next action. A public
URL responding from the PC is labelled as such; it is not proof of access from
outside the home. Device connection is an Overview action. Raw service status,
database-only snapshots, and Storage Spaces are under technical/advanced
controls, not the normal route through the product.

Full backup now records a success marker only after both a database SQL dump
and a media copy have completed. The database is captured before the media
copy to preserve a consistent recovery point while uploads may continue. The
copy checks source/target names, sizes and timestamps before marking success;
it refuses to overwrite an existing file that changed, to protect the prior
copy. This is not a checksum audit or a tested full restore. Optional weekly
copies are disabled by default, require a separate volume (ideally a different
physical disk) and the manager running, and never enable themselves during
migration or upgrade. Failed scheduled runs have bounded retry delays; they
are not marked successful.

Existing-server setup (1.1.1): the home screen can discover a running Compose
library automatically. The user checks the folder and presses one button. Five
visible stages explain the safe snapshot/restore verification; failure leaves
the existing server untouched and offers a retry. If a server image changed
after the initial adoption, re-verification creates a new receipt without
discarding the old one until the isolated restore succeeds. The installer
validates its embedded payload and, if an older manager is open, explains how
to close only that manager and retry. This does not stop the photo server.

The startup switch uses a limited, interactive scheduled task: it starts after
Windows sign-in, not before login. It preserves the independent DDNS task.
Disabling startup does not stop a running server. Unlinking restores the prior
startup configuration. There is no forced Docker/WSL restart or container recreation.

Storage Spaces supports mirror/parity creation using only uniquely verified,
empty, poolable disks, with typed confirmation and Windows elevation. Only the
newly created virtual disk can be formatted; existing partitions are refused.
Adding a disk increases pool capacity, not an existing volume automatically.
No existing-data RAID conversion, delete-volume, prune or uninstall-data action
is provided. Real RAID creation requires eligible empty disks and has not been
hardware-tested on this installation.

New-server wizard (1.1): selects an empty local media folder, prepares the engine
with explicit license acceptance, pins and verifies the Inhouse server image,
creates independent service/volume names, creates and verifies the administrator
over loopback, then verifies recovery before taking ownership. Failed setup can
be resumed in the same folder without overwriting its configuration. Passwords
are not stored by the wizard. Windows prerequisite installation requests UAC and
never automatically reboots. Engine installation is only attempted when absent.

The optional domain enables Caddy HTTPS only after the administrator is created.
DNS and router ports 80/443 must point to that PC; the wizard does not bypass CGNAT
or claim remote access before it is reachable. Without a domain the new server is
loopback-only. Media uses the selected disk; database/model volumes use Docker's
configured Linux data disk. The engine component is downloaded separately.

The program is not Authenticode-signed. Do not instruct people to disable
SmartScreen or their antivirus. Publish the SHA-256 with the download.
