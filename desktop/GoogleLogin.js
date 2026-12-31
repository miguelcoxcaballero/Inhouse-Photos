// Windows host adapter. The shared module owns state, PKCE, single use and expiry.
// Only a transaction and an ephemeral proof live in the originating browser tab.
(async function connect(options) {
  'use strict';
  const output = document.getElementById('message');
  const proofKey = 'inhouse-photos-proof';
  const storage = window.sessionStorage;
  if (options.proof) storage.setItem(proofKey, options.proof);
  const proof = storage.getItem(proofKey);
  const transaction = 'inhouse-photos-transaction';
  const post = (route, body, signal) => fetch(route, {
    method: 'POST',
    credentials: 'omit',
    redirect: 'error',
    headers: {'Content-Type': 'application/x-www-form-urlencoded', 'X-Inhouse-OAuth': proof},
    body, signal
  });
  try {
    if (!proof) throw new Error('missing transaction');
    const oauth = InhouseGoogleOAuth.create({
      // The canonical adapter uses this property for installed-app code flows.
      androidClientId: options.clientId,
      clientId: options.clientId,
      scope: options.scope,
      sessionKey: 'inhouse-photos-picker',
      transactionKey: transaction,
      storage,
      redirectUri: location.origin + '/',
      openAuthUrl(url) {
        const target = new URL(url);
        if (target.origin !== 'https://accounts.google.com') throw new Error('invalid origin');
        // Keep each read-only grant separate even when the Google project is shared.
        target.searchParams.set('include_granted_scopes', 'false');
        location.replace(target.href);
      },
      fetch(url, request) {
        if (url !== 'https://oauth2.googleapis.com/token') throw new Error('invalid endpoint');
        return post('/exchange', request.body, request.signal);
      }
    });
    if (options.proof) {
      history.replaceState(null, '', '/');
      await oauth.request(true);
      return;
    }
    const query = location.search;
    history.replaceState(null, '', '/');
    const result = await oauth.handleCallback(query);
    if (!result || result.scope !== options.scope) throw new Error('invalid callback');
    oauth.signOut();
    storage.removeItem(proofKey);
    if (options.scope === 'https://www.googleapis.com/auth/drive.readonly') {
      output.textContent = 'Ya puedes volver a la aplicación de Fotos.';
      return;
    }
    if (!result.pickerUri) throw new Error('missing selection');
    output.textContent = 'Abriendo tus fotos…';
    location.replace(result.pickerUri);
  } catch {
    storage.removeItem(proofKey);
    storage.removeItem(transaction);
    output.textContent = 'No se ha completado la conexión. Vuelve a Inhouse Photos para intentarlo de nuevo.';
    if (proof) await post('/cancel', '').catch(() => {});
  }
})(INHOUSE_OPTIONS);
