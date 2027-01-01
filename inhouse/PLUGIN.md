# Inhouse Photos para Immich

Este paquete contiene las personalizaciones de Inhouse Photos para Android, iOS, Windows, servidor, galería web, página de descargas, servicios de la suite y traducciones. La base original se obtiene directamente de [Immich](https://github.com/immich-app/immich). `plugin.json` identifica la versión, el commit de origen, el árbol verificado y los archivos de cada componente.

Para usar Inhouse Photos en casa, [descarga la aplicación](https://inhouse.miguelcoxcaballero.com/fotos/). Este ZIP sirve para compilarla desde su código fuente.

## Reconstruir la aplicación

Necesitas Git 2.43 o posterior y Python 3.10 o posterior. Abre una terminal en el directorio que contiene `plugin.json`. Elige una carpeta de salida nueva y corta. En Windows puedes usar `py -3` en lugar de `python3`.

```sh
python3 photos.py assemble ../fotos
```

El comando obtiene la versión exacta de Immich, comprueba cada archivo y reconstruye las fuentes en `../fotos`. Los recursos propios están en `files/`. Los cambios a archivos originales se agrupan en `patches/`. Las entradas de `catalogue/` conservan los enlaces de descarga verificados al publicar el complemento. La compilación requiere las herramientas habituales de Flutter, .NET y Node de cada plataforma. Las claves privadas de firma y los instaladores se distribuyen por separado.

Para comparar la base limpia con el resultado o reutilizar un clon local que ya contiene el commit oficial, puedes ejecutar lo siguiente desde este mismo directorio.

```sh
python3 photos.py assemble ../immich --core-only
python3 photos.py assemble ../fotos-local --cache ../clon-immich --offline
```

## Montar Inhouse con otra versión de Immich

La versión predeterminada es Immich 3.1.0, la base de las aplicaciones distribuidas. Para probar Immich 3.2.4 o 3.3.6, elige uno de estos comandos en la carpeta del ZIP.

```sh
python3 photos.py assemble ../fotos-324 --core 3.2.4
python3 photos.py assemble ../fotos-336 --core 3.3.6
```

El comando verifica la adaptación elegida y los archivos comunes. Para compilar el móvil en Linux usa JDK 21, Bash, curl, patch y sha256sum. Instala Flutter 3.47.2 para 3.3.6 o Flutter 3.47.1 para 3.2.4. En este ejemplo cambia `fotos-336` por `fotos-324` si elegiste 3.2.4.

```sh
preparar="$PWD/prepare-mobile.sh"
(cd ../fotos-336 && bash "$preparar")
(cd ../fotos-336/mobile && dart analyze --fatal-infos && flutter test --no-pub)
```

Este paso obtiene el generador de OpenAPI, comprueba su huella y crea los clientes y esquemas necesarios. El montaje por sí solo no abre bases de datos, sustituye programas instalados ni cambia los canales.

## Probar otra versión de Immich

```sh
python3 photos.py assemble ../prueba --core 3.2.0 --review
```

Para un commit nuevo se combinan los cambios desde la adaptación más cercana de su serie, o la última anterior si la serie es nueva. Si hay ediciones incompatibles, el comando termina con el código 2 y escribe `INHOUSE-CONFLICTS.json`. No uses ese árbol para publicar. La ejecución normal se detiene antes de crear la carpeta si encuentra conflictos.

La extensión se aplica al compilar. Los cambios en Flutter, Kotlin, Swift o WPF requieren generar los binarios de cada plataforma. Las extensiones de flujos de trabajo del servidor Immich por sí solas no pueden modificar esas interfaces. La elección de versiones y el procedimiento de actualización independiente se documentan en [el repositorio del producto](https://github.com/miguelcoxcaballero/Inhouse-Photos/tree/main/inhouse).

## Licencia y procedencia

Se aplica la GNU AGPL v3 incluida en `LICENSE`. Conserva los avisos de autoría, traducciones y licencias de terceros. Inhouse Photos es un proyecto independiente basado en Immich.
