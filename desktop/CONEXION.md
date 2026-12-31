# Conectar el móvil

En Windows, pulsa **Conectar móvil**. Si ya ves el QR, pasa directamente a [Escanear](#escanear).

## Si no tienes una dirección

1. Pulsa **Usar Tailscale**. [Instala Tailscale](https://tailscale.com/download) en el PC y en el móvil. Entra con la misma cuenta en ambos.
2. En el PC, pulsa **Volver a comprobar**. Si Fotos te lo pide, activa **MagicDNS** y **HTTPS Certificates** en [Tailscale](https://login.tailscale.com/admin/dns). El nombre del equipo figurará en los registros públicos de certificados.
3. Revisa el nombre del PC y pulsa **Activar y conectar**.

Solo los dispositivos autorizados de tu red privada podrán llegar a esta pantalla de acceso. Necesitan una cuenta de Fotos o que autorices el QR. Deja el gestor en ejecución y Tailscale conectado en ambos dispositivos.

## Escanear

1. Abre Inhouse Photos en el móvil y pulsa **Escanear QR**.
2. Compara los seis dígitos. Si coinciden, confirma en el móvil y pulsa **Sí, autorizar móvil** en el PC.
3. Elige los álbumes que quieras copiar. Concede acceso solo a las fotos que quieras incluir.

El QR caduca en tres minutos. Puedes pedir otro en **Conectar móvil**. No compartas el QR ni la captura.

## Si ya tienes una dirección

Abre **Ya tengo una dirección HTTPS**. Usa la dirección de tu biblioteca, por ejemplo `https://fotos.ejemplo.com`. Si ya estaba configurada, puedes seguir usándola. Para comprobarla, ábrela desde el móvil.

## Para desconectar

En el PC, ve a **Ajustes → Conexión del móvil → Desconectar**. Se detiene la conexión de Fotos por Tailscale. Las fotos se quedan en el disco. Si sales del gestor, el acceso privado se pausa hasta que lo vuelvas a abrir.
