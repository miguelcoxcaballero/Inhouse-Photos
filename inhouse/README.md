# Mantener Inhouse Photos sobre Immich

La aplicación se forma con dos versiones elegidas en [versions.json](versions.json). `core` fija el commit oficial de Immich. `plugin` fija el complemento de [la rama independiente](https://github.com/miguelcoxcaballero/Inhouse-Photos/tree/inhouse-plugin). `tree` identifica el resultado antes de aplicar los datos de publicación. Cada versión del complemento tiene su propia etiqueta `inhouse-plugin-vX.Y.Z` y un ZIP descargable.

La extensión incluye todas las diferencias de código, interfaz, recursos y pruebas de la aplicación. Los archivos propios se pueden editar como archivos normales en la rama del complemento. Los cambios sobre originales son parches por componente. Se conservan permisos, archivos binarios y eliminaciones. La copia integrada en `main` permite usar los IDE y los procesos de compilación ya existentes. La verificación exige que esa copia coincida con la combinación fijada.

Los complementos del servidor para flujos de trabajo de Immich no pueden sustituir la galería de Flutter ni las ventanas nativas de Windows. Aplicamos esta extensión durante la compilación. El usuario recibe las actualizaciones habituales del gestor y de la app. No necesita instalar un complemento, ejecutar Git ni elegir versiones a mano.

## Probar una actualización en GitHub

1. Abre [Comprobar Immich e Inhouse](https://github.com/miguelcoxcaballero/Inhouse-Photos/actions/workflows/verify-inhouse-plugin.yml) y pulsa **Run workflow** en `main`.
2. Elige **Immich** para el motor o **Inhouse** para el complemento. Escribe el número de la versión publicada y pulsa **Run workflow**.
3. En el resumen de la ejecución, descarga **revision-fotos**. El otro componente sigue fijo. Los canales A y B y las bibliotecas instaladas permanecen intactos.

Si las versiones encajan, `propuesta/upgrade.json` identifica la revisión de partida y la huella del parche ensayado. Revisa y compila el cambio antes de publicarlo. Si hay conflictos, `revision.json` indica qué archivos hay que resolver y se omite el parche. Los archivos de la ejecución están disponibles siete días.

Para hacer la misma comprobación en tu equipo, ejecuta `python3 -m inhouse.review Immich 3.2.4 ../revision` desde la raíz del proyecto. Usa `Inhouse` y el número de versión del complemento para cambiar solo ese componente. El comando requiere un directorio de salida nuevo. Devuelve 2 si hay conflictos.

## Comprobar y reconstruir

Usa Python 3.10 o posterior y Git 2.43 o posterior desde la raíz del producto. El primer comando trae las dos revisiones a referencias privadas del clon. En Windows usa `py -3` si no tienes el comando `python3`.

```sh
python3 -m unittest discover -s inhouse/tests
python3 inhouse/photos.py verify
python3 inhouse/photos.py assemble ../fotos-compilable --offline
python3 inhouse/photos.py assemble ../immich-limpio --core-only --offline
```

Se trabaja con un índice de Git temporal. Los comandos no cambian de rama ni reemplazan una carpeta de salida. `verify`, `export`, `pin` y `propose` comprueban que no haya cambios locales de aplicación pendientes. Para comprobar una versión histórica usa `--source` con el identificador del commit explícito. `--offline` impide la descarga de referencias ausentes.

La entrega conserva en el repositorio principal los flujos de CI, la documentación raíz y los catálogos de actualización. Los APK y ZIP firmados son resultados de publicación. La compilación admite el número de versión de `mobile/pubspec.yaml` y los campos de descarga que se pueden regenerar exactamente con los manifiestos vigentes. Un cambio de plantilla, de host, de código, de recurso o de dependencia sí requiere revisar el complemento.

## Actualizar solo un componente

Si tu repositorio contiene Inhouse 1.0.5, 1.0.6 o 1.0.7, actualiza primero la herramienta de composición. Desde una rama de trabajo limpia, copia `photos.py` del ZIP de la versión 1.0.13 en `inhouse/photos.py`. Revisa el cambio y confírmalo en Git. La herramienta actualizada usa los enlaces del catálogo de tu rama incluso cuando se añade una página nueva. La versión de Immich permanece fija.

En estos ejemplos reemplaza la versión por una publicación disponible. Cada comando mantiene el otro componente fijado. La opción `--plugin-ref` admite el commit local de una nueva versión todavía en pruebas.

```sh
python3 inhouse/photos.py propose ../cambio-inhouse --plugin 1.0.13
python3 inhouse/photos.py propose ../cambio-immich --core 3.2.0
```

El comando ensaya el parche sobre el commit de partida y compara el árbol resultante. En caso de éxito genera `upgrade.json` y `upgrade.patch` en una carpeta nueva. Para revisar uno de los cambios y aplicarlo en una rama de trabajo limpia, sigue este ejemplo.

```sh
git switch -c revisar-inhouse
git apply --stat ../cambio-inhouse/upgrade.patch
git apply --check --index ../cambio-inhouse/upgrade.patch
git apply --index ../cambio-inhouse/upgrade.patch
git diff --cached --stat
```

Comprueba el código, las migraciones y los límites de los canales antes de confirmar el cambio. Tras confirmarlo ejecuta `python3 inhouse/photos.py verify` y las pruebas de plataforma. `propose` actualiza el archivo de versiones en el parche, conserva los artefactos y catálogos de publicación y no publica nada por sí mismo.

Para repetir las pruebas de compatibilidad con los repositorios 1.0.5 a 1.0.12, ejecuta `python3 inhouse/tests/check_previous_host.py` tras `verify`. Necesitas Node y el SDK de .NET 8. Cada proyecto conserva su propia revisión de Immich. El comando ensaya los parches en índices temporales, compila los proyectos de importación originales y comprueba las descargas. Si ya tienes las revisiones, añade `--offline`.

## Probar solo el motor en una copia de trabajo

Esta prueba reproduce un avance de 14 cambios oficiales después de Immich 3.1.0. Usa una copia local del proyecto que ya tenga fijado el complemento 1.0.13. El ejemplo genera una propuesta de revisión. La revisión intermedia de Immich carece de etiqueta de distribución.

```sh
python3 inhouse/photos.py verify
git fetch --no-tags --depth=1 --no-write-fetch-head https://github.com/immich-app/immich.git af5ff4983ac327bf2d9412a256cec6b3ce1ef7d2:refs/inhouse/prueba-310
python3 inhouse/photos.py propose ../prueba-motor --core-ref refs/inhouse/prueba-310 --offline
```

Comprueba en `upgrade.json` que `components.plugin.commit` siga siendo el de `inhouse/versions.json`. Las pruebas de servidor y Flutter pasaron en esta combinación. Para una publicación elige una etiqueta oficial, comprueba la migración de la base de datos y ejecuta las pruebas de cada plataforma.

## Resolver una actualización de Immich

```sh
python3 inhouse/photos.py assemble ../revisar-base --core 3.2.0 --review
```

Primero se reconstruye el complemento contra su base real. Después Git hace una fusión a tres bandas con la versión candidata. Se combinan claves de traducción independientes y se mantiene la numeración de la aplicación. Si cambian los dos lados de la misma función, el comando normal se detiene. Con `--review` devuelve 2, conserva el árbol de trabajo aislado y enumera las rutas en `INHOUSE-CONFLICTS.json`. Revisa también los conflictos de archivos binarios y eliminaciones. Una carpeta con ese informe nunca es publicable.

Immich 3.2.0 es una prueba real de este límite. La primera edición del complemento usa 3.1.0. Para portar una versión incompatible, resuelve los cambios en una rama del producto, ejecuta las pruebas del móvil, el servidor y Windows, confirma el resultado y exporta una versión del complemento con la nueva base explícita. Antes de cambiar el motor del servidor revisa por separado las migraciones y la compatibilidad con bibliotecas anteriores.

## Publicar cambios del complemento

Después de probar y confirmar los cambios en el producto, exporta un directorio nuevo. `export` compara las fuentes confirmadas con la versión oficial indicada, comprueba los SHA-256 y exige que la reconstrucción sea idéntica al árbol esperado.

```sh
python3 inhouse/photos.py export ../paquete-inhouse --version 1.0.14
python3 inhouse/photos.py verify --package ../paquete-inhouse
```

Para cambiar la base de autoría, añade `--core X.Y.Z` a ambos comandos. Para evitar conservar archivos obsoletos, prepara la siguiente revisión en un árbol limpio de la rama `inhouse-plugin`. Sustituye allí el contenido generado por el directorio exportado con sus archivos ocultos. Mantén `.gitattributes` y añade los recursos con `git add -f -- files patches catalogue plugin.json photos.py README.md LICENSE .gitattributes`. Revisa las eliminaciones y el diff antes de confirmar. Los identificadores del manifiesto y las sumas se recalculan mediante `export`.

Prueba el commit recién creado con `--plugin-ref`, crea una nueva etiqueta inmutable, publica primero la rama y la etiqueta, y fija esa revisión en el producto. Para un complemento ya publicado usa lo siguiente.

```sh
python3 inhouse/photos.py pin --plugin 1.0.13
python3 inhouse/photos.py verify
```

`pin` solo escribe el archivo de versiones cuando el código confirmado coincide. Publica los clientes siguiendo [AGENTS.md](../AGENTS.md). Las aplicaciones nativas se recompilan y se firman donde corresponda. No se modifica la identidad de Android ni el canal B. El actualizador común y el módulo de autenticación conservan sus revisiones independientes en `inhouse-updater.lock.json` y `inhouse-oauth.lock.json`.
