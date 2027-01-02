# Inhouse Photos

Guarda las fotos y los vídeos del móvil en tu ordenador.

[Descargar Inhouse Photos](https://inhouse.miguelcoxcaballero.com/fotos/) · [Instalador de Windows](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v3.1.119/Inhouse-Photos-Server-Full-Setup.exe) · [Android 3.1.104 · B](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/v3.1.104-a/Inhouse-Photos.apk) · [Android 3.1.115 · A](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/v3.1.115-a/Inhouse-Photos.apk)

## Primeros pasos

1. En Windows, instala Fotos y pulsa **Elegir carpeta**.
2. Pulsa **[Conectar móvil](https://inhouse.miguelcoxcaballero.com/fotos/conectar/)**. Escanea el QR con la app y confirma el mismo número en ambos dispositivos.
3. Elige los álbumes que quieras copiar. Deja el PC encendido durante la copia.

Para ver tu biblioteca, pulsa **Abrir Fotos**. Para guardar otra copia en un segundo disco, abre **Copias**.

¿Ya usas Fotos? Pulsa **Actualizar** o abre **Ajustes → Buscar actualizaciones**. En la 3.1.99, pulsa **Ajustes → Actualizar Inhouse Photos**. Si te pide una carpeta, elige **Ya tengo una biblioteca**.

## Importar desde Google Fotos

En Windows, pulsa **Importar → Toda la biblioteca**. [Ver la guía de cuatro pasos con capturas](https://inhouse.miguelcoxcaballero.com/fotos/google/).

- **Conectar con Google → Usar el navegador**. Pide el enlace por correo en [Takeout](https://takeout.google.com/settings/takeout/custom/photos). Guarda todos los ZIP en Descargas y confirma el total en Fotos.
- **Conectar con Google → Crear e importar**. Si usas [Drive para ordenadores](https://www.google.com/drive/download/), elige **Añadir a Drive** en Takeout y confirma. Fotos traerá la copia automáticamente.
- **Usar archivos ZIP**. Elige una copia que ya tengas en el PC o en otro disco.

Para traer solo algunas fotos, pulsa **Elegir fotos y vídeos → Abrir Google Fotos**. Descarga tu selección y vuelve a **Elegir archivos**. Si usas la [conexión directa](desktop/GOOGLE.md), puedes elegir las fotos en el selector de Google. Los originales se quedan en Google.

## Immich y el complemento de Inhouse

El [complemento Inhouse](https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/tag/inhouse-plugin-v1.3.2) se aplica al compilar. Puedes [actualizar Immich e Inhouse por separado](inhouse/README.md) o [probar Android con otra base](https://github.com/miguelcoxcaballero/Inhouse-Photos/actions/workflows/verify-inhouse-android-core.yml). Las descargas conservan [las versiones elegidas](inhouse/versions.json) y los actualizadores habituales.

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

Android usa el [actualizador común de las cinco apps](https://github.com/miguelcoxcaballero/inhouse-services-updater). En **Ajustes → Actualizaciones** puedes elegir **A: cambios recientes; B: versiones revisadas** y comprobar manualmente. El popup es opcional, muestra versiones y cambios breves y permite aplazarlo 14 días. B solo se publica por petición expresa. A incluye todas las versiones A y B y ofrece la de mayor `versionCode`; B recibe solo versiones B. [Reglas de sincronización](UPDATER.md) · [Compilación, firma, JNI y descarga verificados](https://github.com/miguelcoxcaballero/Inhouse-Photos/actions/runs/53243288836).
