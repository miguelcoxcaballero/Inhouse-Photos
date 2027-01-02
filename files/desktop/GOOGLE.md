# Traer toda tu biblioteca de Google Fotos

En el PC, abre **Importar → Toda la biblioteca → Conectar con Google**. Tus fotos y vídeos se quedan en Google. [Guía con capturas](https://inhouse.miguelcoxcaballero.com/fotos/google/).

Si hay fotos que solo se distinguen por una mayúscula, importa los ZIP sin descomprimirlos. Así Windows no mezcla archivos con nombres parecidos. Si los datos se pueden atribuir a varias fotos, Fotos guarda los originales y muestra un aviso.

## Sin instalar Drive

1. Pulsa **Usar el navegador**. En [Google Takeout](https://takeout.google.com/settings/takeout/custom/photos), mantén todos los álbumes seleccionados. Elige el enlace por correo, formato **ZIP** y **Crear exportación**.
2. Cuando llegue el correo de Google, guarda todos los ZIP en **Descargas** sin descomprimirlos. Puedes minimizar Fotos mientras esperas.
3. Comprueba que el número del botón **Importar** coincida con el del correo. Pulsa el botón para guardar las fotos en tu biblioteca.

Fotos solo detecta las nuevas partes de Takeout en Descargas y te pide confirmación antes de abrirlas. Si los ZIP ya estaban ahí o los guardaste en otra carpeta, pulsa **Elegir ZIP**. Si cerraste Fotos, abre **Toda la biblioteca → Usar archivos ZIP**.

## Automático con Drive para ordenadores

1. Inicia sesión en [Drive para ordenadores](https://www.google.com/drive/download/) con la cuenta de Google Fotos. Si hay varias, pulsa **Elegir Mi unidad** en Fotos y elige la carpeta de esa cuenta.
2. Pulsa **Crear e importar**. En Google Takeout, mantén todos los álbumes seleccionados. Elige **Añadir a Drive**, formato **ZIP** y **Crear exportación**.
3. Deja Fotos abierto. Cuando lleguen los ZIP, los importará automáticamente. Puedes minimizar la ventana y [ver los pasos](https://inhouse.miguelcoxcaballero.com/fotos/google/#copia).

Necesitas espacio en Drive y en el PC. [Consulta tus exportaciones](https://takeout.google.com/manage) si la copia tarda en llegar. Fotos espera hasta siete días o hasta que cierres la ventana.

Compara el número de ZIP con el del correo de Google. Si coincide, puedes pulsar **Ya están todos los ZIP** cuando aparezca. Si faltan partes, deja la ventana abierta. Fotos espera hasta 15 minutos para reunir las fotos y sus datos. Tras guardar las fotos, busca más partes de esa exportación durante una hora. Cerrar la ventana detiene la búsqueda.

Si llega otra parte más tarde, pulsa **Usar una copia anterior**. Fotos omite los originales ya guardados, conserva sus datos y respeta la papelera. Si la fecha llega después de guardarse el original, aparece un aviso y se mantiene la fecha del PC.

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
3. Crea un [cliente OAuth de escritorio](https://console.cloud.google.com/auth/clients) y descarga su JSON. En el gestor, abre **Importar**, pulsa el icono de ajustes de arriba a la derecha y elige **Elegir archivo**. El cliente se guarda cifrado para el usuario de Windows. No lo subas al repositorio ni lo compartas por chat.

El inicio de sesión usa el módulo de Inhouse en el navegador. Cada flujo solicita su propio permiso de lectura. Puedes [revocar el acceso](https://myaccount.google.com/connections). Desde marzo de 2025, [la API de Google Fotos](https://developers.google.com/photos/support/updates) exige seleccionar elementos para acceder a una biblioteca existente. La copia completa requiere autorizar la exportación en Takeout.
