# Traer toda tu biblioteca de Google Fotos

1. Inicia sesión en [Drive para ordenadores](https://www.google.com/drive/download/). Abre **Importar → Toda la biblioteca → Conectar con Google** en Inhouse Photos.
2. Pulsa **Crear e importar**. En [Google Takeout](https://takeout.google.com/settings/takeout/custom/photos) selecciona Google Fotos con todos los álbumes. Elige **Añadir a Drive**, formato **ZIP** y **Crear exportación**.
3. Deja Fotos abierto. Puedes minimizar la ventana. Fotos esperará los ZIP y los guardará en tu biblioteca del PC.

Durante la espera, pulsa [**Ver los pasos**](https://inhouse.miguelcoxcaballero.com/fotos/google/#copia) si necesitas consultar qué elegir en Google.

**Si ya tienes una copia**, pulsa **Usar una copia anterior**. Si tienes varias cuentas, pulsa **Elegir Mi unidad** y selecciona la de Google Fotos. Puedes hacerlo antes de pedir la copia.

Usa la misma cuenta en Drive y Takeout. Necesitas espacio en Drive y en el PC. Puedes [ver tus exportaciones](https://takeout.google.com/manage) mientras esperas. Fotos espera hasta siete días, o hasta que cierres la ventana.

Si Google envía la copia en partes, Fotos las reúne. Al terminar, compara el total de ZIP con el correo de Google. Si falta alguno, espera a que llegue y pulsa **Usar una copia anterior**. Se omitirán los originales ya guardados.

**Si prefieres no usar Drive**, pide a Google el enlace por correo, deja todos los ZIP en Descargas sin descomprimirlos y pulsa **Usar archivos ZIP → Buscar en Descargas**.

## Conexión directa

Una vez configurada, pulsa **Continuar con Google**. Si ya hay una copia, puedes importarla o pedir otra. Para una nueva, pulsa **Abrir Google Takeout**, elige **Añadir a Drive** y confirma la exportación. Fotos espera la entrega y descarga los ZIP. Puedes minimizar la ventana.

Google pide permiso de lectura de todo Drive. Fotos solo busca tus ZIP de Takeout. Los originales y la exportación se conservan en Google. En el PC necesitas espacio para los ZIP temporales y las fotos. Los temporales se eliminan al terminar o cancelar.

Compara el número de ZIP con el correo de Google. La entrega puede llegar por partes. Si aparece otro ZIP más tarde, repite la importación. La biblioteca reconoce los originales repetidos.

## Traer solo algunas fotos

1. Abre **Importar → Elegir fotos y vídeos → Abrir Google Fotos**.
2. Selecciona las fotos y pulsa **Descargar** en el menú de Google Fotos.
3. Vuelve a Inhouse, pulsa **Elegir archivos** y selecciona las fotos, los vídeos o el ZIP. Pulsa **Importar**.

Esta opción conserva los datos que ya contienen los archivos. Para incluir los cambios de fecha y ubicación hechos en Google Fotos, usa Takeout.

Si tienes configurada la **Conexión directa**, verás **Conectar con Google**. El selector permite elegir hasta 2.000 elementos por sesión. Google omite la ubicación y puede convertir los vídeos. La opción **Usar archivos descargados** sigue disponible.

## Configuración para quien administra la aplicación

Solo se necesita para la conexión directa o el selector.

1. En un proyecto de Google Cloud, activa [Google Drive API](https://console.cloud.google.com/apis/library/drive.googleapis.com) para la conexión directa o [Photos Picker API](https://console.cloud.google.com/apis/library/photospicker.googleapis.com) para una selección.
2. Configura el consentimiento en [Google Auth Platform](https://console.cloud.google.com/auth/overview). Para una prueba, incluye la cuenta que va a importar entre los usuarios de prueba. La distribución pública de permisos restringidos está sujeta a la revisión de Google.
3. Crea un [cliente OAuth de escritorio](https://console.cloud.google.com/auth/clients) y descarga su JSON. En el gestor, pulsa **Conexión directa → Elegir archivo**. El cliente se guarda cifrado para el usuario de Windows. No lo subas al repositorio ni lo compartas por chat.

El inicio de sesión usa el módulo de Inhouse en el navegador. Cada flujo solicita su propio permiso de lectura. Puedes [revocar el acceso](https://myaccount.google.com/connections). Desde marzo de 2025, [la API de Google Fotos](https://developers.google.com/photos/support/updates) exige seleccionar elementos para acceder a una biblioteca existente. La copia completa requiere autorizar la exportación en Takeout.
