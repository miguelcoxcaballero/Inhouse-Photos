# Inhouse Photos

A private photo and video library for your own computer. Browse from Android or the web, back up new files, and manage the Windows server from one clear dashboard.

[Download Inhouse Photos](https://inhouse.miguelcoxcaballero.com/fotos/) · [Windows server installer](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v3.1.112/Inhouse-Photos-Server-Full-Setup.exe) · [Android 3.1.104 · B](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/v3.1.104-a/Inhouse-Photos.apk) · [Android 3.1.111 · A](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/v3.1.111-a/Inhouse-Photos.apk)

## Get started

1. Install Inhouse Photos Server on a Windows 10/11 computer. Choose a disk or a folder for a new library. For an existing library, keep the same location and use **Ajustes → Actualizar Inhouse Photos**. The new manager will offer subsequent updates when they become available.
2. Open **Conectar móvil** in the Windows manager. Sign in as an administrator there once; the manager saves only a Windows-encrypted session, not the password. Show the temporary QR code.
3. In the updated Android or iOS app, scan the QR (or open the link with the phone camera), check the matching six-digit number and approve on both phone and PC. The QR expires after three minutes and cannot be reused. Manual HTTPS address and account sign-in remain available. On iPhone, an unsigned build is available through the [SideStore source](https://raw.githubusercontent.com/miguelcoxcaballero/Inhouse-Photos/main/altstore-source.json), which requires SideStore setup and periodic signing renewal; the in-app scanner works even when iOS does not open an unsigned app directly from a web link.

The computer must remain on for remote access. Check the address from the phone using mobile data; a successful test on the PC alone does not prove that it works outside your home. The Windows manager keeps your existing library in place and makes backup status and disk space visible, but a second copy on another disk is still recommended.

## Importar desde Google Fotos

En Windows abre **Importar → Obtener mi copia → Abrir Google Takeout**. Para traer toda la biblioteca, solicita una exportación de [Google Fotos](https://takeout.google.com/settings/takeout/custom/photos). Cuando Google la prepare, descarga todas las partes y pulsa **Buscar en Descargas**. Comprueba que el número de ZIP coincide con el que indica Google antes de importar. También puedes seleccionar los ZIP a mano o elegir la carpeta descomprimida. Incluye los JSON para recuperar las fechas, descripciones, ubicaciones y álbumes que contenga la exportación.

Para copiar una selección, configura una vez un cliente OAuth de escritorio con [Photos Picker API](https://developers.google.com/photos/picker/guides/get-started) y elige hasta 2.000 elementos por sesión. Google exige una selección y excluye los datos geográficos. El gestor solicita acceso de lectura y conserva intacta la biblioteca de Google. Consulta [los requisitos y las pruebas de importación](desktop/README.md).

## Immich y el complemento de Inhouse

La [versión del motor original y la del complemento](inhouse/versions.json) se eligen por separado. El [ZIP del complemento](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/tag/inhouse-plugin-v1.0.3) permite reconstruir la aplicación con su diseño y funciones. Para cambiar solo una versión, consulta [la guía de compilación y actualización](inhouse/README.md). Las versiones instaladas en el móvil y el ordenador siguen usando sus actualizadores habituales.

## Building

The Windows manager builds with `powershell -File desktop/build.ps1`. Its non-mutating checks are `--self-test`, `--verify-installation`, and the installer's `--verify-payload`.

For Android, install Flutter and run:

```sh
cd mobile
flutter pub get
dart run easy_localization:generate -S ../i18n
dart run bin/generate_keys.dart
flutter build apk --release
```

Published Android APKs must follow [AGENTS.md](AGENTS.md), including the permanent signing certificate and update-manifest checks. The unsigned iOS package is built by the `Build Inhouse Photos iOS (unsigned)` GitHub Action.

## Source and acknowledgements

Inhouse Photos is an independent extension built on [Immich](https://github.com/immich-app/immich) v3.1.0. The underlying compatibility protocol and some internal service identifiers remain unchanged so existing libraries and clients continue to work. This project is not affiliated with or endorsed by the upstream project. The corresponding source is available here under the [GNU AGPL v3](LICENSE); copyright and third-party notices remain in the source and the app's legal information.

## Inhouse services updater

Android usa el [actualizador común de las cinco apps](https://github.com/miguelcoxcaballero/inhouse-services-updater). En **Ajustes → Actualizaciones** puedes elegir **A: cambios recientes; B: versiones revisadas** y comprobar manualmente. El popup es opcional, muestra versiones y cambios breves y permite aplazarlo 14 días. B solo se publica por petición expresa. A incluye todas las versiones A y B y ofrece la de mayor `versionCode`; B recibe solo versiones B. [Reglas de sincronización](UPDATER.md) · [Compilación, firma, JNI y descarga verificados](https://github.com/miguelcoxcaballero/Inhouse-Photos/actions/runs/38178220703).
