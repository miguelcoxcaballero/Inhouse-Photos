# Pruebas de importación y actualización

Ejecuta los comandos desde la raíz del proyecto. Los archivos de prueba se generan en carpetas temporales. Las pruebas simulan los servicios de Google y no acceden a cuentas personales.

## Conexión en el navegador

Con Python, Playwright, Chromium o Chrome, .NET 8 y Node, ejecuta `python3 .github/scripts/verify_google_return.py`. Comprueba en una pestaña temporal la conexión de toda la biblioteca, la elección de fotos y la cancelación de Google. La prueba usa el mismo módulo de Inhouse y la página local de la aplicación. Las respuestas de Google se simulan dentro del navegador. El único tráfico permitido por la prueba es el del servidor local.

## Lectura de una biblioteca grande

Con .NET 8 y Node.js, ejecuta

```sh
dotnet run --project desktop/tests/PhotoImports
dotnet run --configuration Release --project .github/scripts/live_import -- --scale
dotnet run --configuration Release --project .github/scripts/live_import -- --drive-scale
```

El primer comando comprueba el inicio de sesión, los permisos solicitados, las interrupciones y la detección de exportaciones. El segundo construye 50 ZIP en orden inverso. Cada uno de los 100.000 elementos lleva un identificador único y tiene su JSON en otra parte. La prueba cancela el primer análisis, vuelve a empezar y contrasta cada identificador con el título, el álbum, la fecha, el GPS, la descripción y los indicadores de favorito y archivo. El tiempo medido corresponde a la lectura local de las muestras.

La prueba de Drive simula una entrega de 104.960 elementos en 512 ZIP. El cliente real de Fotos renueva el permiso, lee el listado por páginas y reanuda una descarga interrumpida. Mientras descarga aparecen más ZIP y falta una parte intermedia. La prueba comprueba que Fotos espera a que se estabilice la entrega, lee cada original con sus metadatos y elimina las copias temporales. Las respuestas HTTP se generan en memoria. No hace falta una cuenta de Google.

## Importación al servidor

Se necesitan Python 3.10 o posterior, Docker Compose v2 y .NET 8. Con FFmpeg y FFprobe instalados, ejecuta

```sh
python3 .github/scripts/live_import/check.py --batch
```

La prueba usa la versión de servidor fijada por el gestor de Windows. Crea una biblioteca aislada, accesible por la interfaz local a través de un puerto aleatorio. Importa una selección, una exportación dividida y un álbum de 210 elementos que incluye un vídeo. Interrumpe la copia tras los 12 primeros originales y la repite. El cuarto ZIP aparece cuando ya se han enviado las primeras 105 fotos con sus datos. Se contrasta cada original con el archivo que devuelve el servidor. Se verifican los JSON completos guardados en los XMP antes de retirar el proyecto temporal.

El cliente de prueba simula además tres respuestas perdidas después de que el servidor haya creado el álbum, asignado su título y añadido sus primeras fotos. Al reanudar debe quedar un álbum privado con los 210 originales. Sin `--batch` se ejecutan los casos pequeños.

## Actualizar y volver a la versión anterior

Con las dos imágenes de servidor y las imágenes de base de datos y caché fijadas en el proyecto ya cargadas en Docker, ejecuta

```sh
python3 .github/scripts/live_import/verify_upgrade.py
```

La prueba conserva los volúmenes de una instalación desechable, cambia la imagen y vuelve a la anterior. Comprueba la sesión, los álbumes y también una foto añadida después del cambio. Este resultado se aplica únicamente a las versiones con esquema compatible que comprueba el script.

## Protección de discos

El flujo de Windows ejecuta [verify_storage_selection.ps1](../verify_storage_selection.ps1). Usa objetos ficticios para cada orden de almacenamiento y rechaza órdenes desconocidas. Comprueba el inventario incluso sin permisos elevados. En el ejecutor de Windows comprueba además la selección, el espejo, la paridad y la ampliación de un grupo. Todas las operaciones se simulan en memoria.
